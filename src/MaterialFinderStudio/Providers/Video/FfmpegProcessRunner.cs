using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using MaterialFinderStudio.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MaterialFinderStudio.Providers.Video;

/// <summary>
/// Real ffmpeg process execution. Both redirected streams are drained
/// continuously on separate tasks (blocking ReadToEnd before exit deadlocks on
/// full pipe buffers). Cancellation and timeout kill the entire process tree.
/// </summary>
public sealed class FfmpegProcessRunner : IFfmpegRunner
{
    private const int StdErrorTailLength = 8000;
    private static readonly TimeSpan AvailabilityProbeTimeout = TimeSpan.FromSeconds(10);

    private readonly RenderOptions _options;
    private readonly ILogger<FfmpegProcessRunner> _logger;

    private volatile bool _availabilityChecked;
    private volatile bool _isAvailable;
    private string? _versionString;
    private readonly object _availabilityLock = new();

    public FfmpegProcessRunner(IOptions<RenderOptions> options, ILogger<FfmpegProcessRunner> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public string? VersionString => EnsureAvailabilityProbed() ? _versionString : null;

    public bool IsAvailable() => EnsureAvailabilityProbed();

    private bool EnsureAvailabilityProbed()
    {
        if (!_availabilityChecked)
        {
            lock (_availabilityLock)
            {
                if (!_availabilityChecked)
                {
                    (_isAvailable, _versionString) = ProbeAvailability();
                    _availabilityChecked = true;
                    if (_isAvailable)
                    {
                        _logger.LogInformation("ffmpeg available: {VersionString} ({FfmpegPath})", _versionString, _options.FfmpegPath);
                    }
                    else
                    {
                        _logger.LogWarning("ffmpeg NOT available at '{FfmpegPath}'. Set Render:FfmpegPath to the executable path.", _options.FfmpegPath);
                    }
                }
            }
        }

        return _isAvailable;
    }

    private (bool isAvailable, string? version) ProbeAvailability()
    {
        try
        {
            using var process = new Process();
            process.StartInfo = BuildStartInfo(["-version"]);
            process.Start();

            // -version output is tiny; ReadToEnd here cannot deadlock.
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();

            using var timeoutCts = new CancellationTokenSource(AvailabilityProbeTimeout);
            process.WaitForExitAsync(timeoutCts.Token).GetAwaiter().GetResult();

            var firstLine = (outputTask.IsCompleted ? outputTask.Result : string.Empty)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();

            return (process.ExitCode == 0 && !string.IsNullOrEmpty(firstLine), firstLine);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or OperationCanceledException or AggregateException)
        {
            _logger.LogDebug(exception, "ffmpeg availability probe failed for '{FfmpegPath}'", _options.FfmpegPath);
            return (false, null);
        }
    }

    public async Task<FfmpegRunResult> RunAsync(IReadOnlyList<string> arguments, Action<string>? onOutput, CancellationToken ct)
    {
        using var process = new Process();
        process.StartInfo = BuildStartInfo(arguments);

        var stderrBuffer = new StringBuilder();
        var syncRoot = new object();

        void AppendStdError(string chunk)
        {
            lock (syncRoot)
            {
                stderrBuffer.Append(chunk);
                if (stderrBuffer.Length > StdErrorTailLength)
                {
                    stderrBuffer.Remove(0, stderrBuffer.Length - StdErrorTailLength);
                }
            }
        }

        try
        {
            process.Start();
        }
        catch (Win32Exception exception)
        {
            _logger.LogError(exception, "Failed to start ffmpeg at '{FfmpegPath}'", _options.FfmpegPath);
            return new FfmpegRunResult(false, -1, $"Failed to start ffmpeg at '{_options.FfmpegPath}': {exception.Message}");
        }

        var stdoutTask = DrainStreamAsync(process.StandardOutput, _ => { });
        var stderrTask = DrainStreamAsync(process.StandardError, line =>
        {
            AppendStdError(line + Environment.NewLine);

            // ffmpeg writes all progress ("frame= ... time= ...") to stderr.
            if (line.Contains("time=", StringComparison.Ordinal))
            {
                try
                {
                    onOutput?.Invoke(line);
                }
                catch (Exception callbackException)
                {
                    _logger.LogWarning(callbackException, "ffmpeg progress callback threw; ignoring");
                }
            }
        });

        var timedOut = false;
        var timeoutMilliseconds = Math.Max(1, _options.TimeoutMinutes) * 60_000L;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(timeoutMilliseconds));

            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Either the internal timeout token fired or the caller cancelled;
            // distinguish them below and kill the process tree either way.
            timedOut = !ct.IsCancellationRequested;
        }

        if (timedOut || ct.IsCancellationRequested)
        {
            TryKillProcessTree(process);
        }

        await Task.WhenAll(stdoutTask, stderrTask);
        await process.WaitForExitAsync(CancellationToken.None);

        var exitCode = timedOut ? -1 : process.ExitCode;
        var reason = timedOut
            ? $"ffmpeg timed out after {_options.TimeoutMinutes} minute(s)."
            : ct.IsCancellationRequested
                ? "ffmpeg run was cancelled."
                : null;

        string stdErrorTail;
        lock (syncRoot)
        {
            stdErrorTail = stderrBuffer.ToString();
        }

        if (reason is not null)
        {
            stdErrorTail = reason + Environment.NewLine + stdErrorTail;
            _logger.LogWarning("ffmpeg run ended abnormally: {Reason}", reason);
        }

        return new FfmpegRunResult(!timedOut && !ct.IsCancellationRequested && exitCode == 0, exitCode, stdErrorTail);
    }

    /// <summary>
    /// Reads one stream line-by-line until EOF so the pipe buffer can never fill
    /// up and deadlock the child process.
    /// </summary>
    private static async Task DrainStreamAsync(StreamReader reader, Action<string> onLine)
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            onLine(line);
        }
    }

    private ProcessStartInfo BuildStartInfo(IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _options.FfmpegPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    private void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                _logger.LogInformation("Killed ffmpeg process tree (pid {ProcessId})", process.Id);
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Failed to kill ffmpeg process tree (pid {ProcessId})", process.Id);
        }
    }
}
