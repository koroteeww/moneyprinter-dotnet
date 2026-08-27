using System.Globalization;
using MaterialFinderStudio.Configuration;
using Microsoft.Extensions.Options;

namespace MaterialFinderStudio.Services;

/// <summary>
/// Pure, deterministic ffmpeg argument builder (slice B6). Produces ONE ffmpeg
/// invocation for the whole video: per-scene single-frame image inputs expanded
/// by Ken Burns zoompan to exactly the scene's frame count, per-scene audio
/// inputs padded to scene length, a single concat of all video+audio pairs,
/// then H.264/AAC muxing with +faststart.
///
/// IMPORTANT: image inputs must NOT use "-loop 1". zoompan duplicates every
/// input frame d times, so a looped input multiplies into an hours-long render.
///
/// Current transition model: "cut" is a plain concat; "fade" is a fade-in on
/// the incoming scene's first FadeDurationSeconds. Crossfades (xfade chains)
/// are intentionally out of scope for this slice — they require restructuring
/// the concat graph and are planned separately.
/// </summary>
public sealed class FfmpegCommandPlanner : IFfmpegCommandPlanner
{
    public const string TransitionCut = "cut";
    public const string TransitionFade = "fade";

    private static readonly HashSet<string> AllowedTransitions = new(StringComparer.OrdinalIgnoreCase)
    {
        TransitionCut,
        TransitionFade
    };

    private readonly RenderOptions _options;

    public FfmpegCommandPlanner(IOptions<RenderOptions> options)
    {
        _options = options.Value;
    }

    public FfmpegPlan Plan(IReadOnlyList<PlannedScene> scenes, string outputFilePath)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        if (scenes.Count == 0)
        {
            throw new ArgumentException("At least one scene is required to plan an ffmpeg command.", nameof(scenes));
        }

        if (string.IsNullOrWhiteSpace(outputFilePath))
        {
            throw new ArgumentException("Output file path is required.", nameof(outputFilePath));
        }

        if (_options.Width <= 0 || _options.Height <= 0 || _options.Fps <= 0)
        {
            throw new InvalidOperationException(
                $"Invalid RenderOptions: Width={_options.Width}, Height={_options.Height}, Fps={_options.Fps} must all be positive.");
        }

        var arguments = new List<string> { "-y" };
        var filterParts = new List<string>(capacity: (scenes.Count * 2) + 1);
        var totalDuration = 0d;

        for (var i = 0; i < scenes.Count; i++)
        {
            var scene = scenes[i];

            if (scene.DurationSeconds <= 0)
            {
                throw new ArgumentException(
                    $"Scene {scene.SceneNumber} has non-positive duration {scene.DurationSeconds.ToString(CultureInfo.InvariantCulture)}.",
                    nameof(scenes));
            }

            if (!AllowedTransitions.Contains(scene.Transition))
            {
                throw new ArgumentException(
                    $"Scene {scene.SceneNumber} has unknown transition '{scene.Transition}'. Allowed: cut, fade.",
                    nameof(scenes));
            }

            // Input indices: image = 2*i, audio = 2*i + 1.
            var imageInputIndex = 2 * i;
            var audioInputIndex = (2 * i) + 1;

            // Single-frame image input: the zoompan filter below expands it to
            // exactly `frames` output frames. Never add "-loop 1" here — zoompan
            // duplicates each input frame d times, so a looped input would
            // multiply the render length by the frame count (hours-long bug).
            arguments.Add("-i");
            arguments.Add(scene.ImagePath);
            arguments.Add("-i");
            arguments.Add(scene.AudioPath);

            var frames = (int)Math.Round(scene.DurationSeconds * _options.Fps);

            // Scale/crop normalizes any source aspect ratio; setsar=1 discards the
            // source JPEG's non-square pixel SAR (e.g. 5913:5912) — concat requires
            // identical SAR on every input and would fail with "Failed to configure
            // output pad" otherwise. zoompan then produces the Ken Burns motion over
            // exactly the scene's frame count.
            var videoChain =
                $"[{imageInputIndex}:v]" +
                $"scale={_options.Width}:{_options.Height}:force_original_aspect_ratio=increase," +
                $"crop={_options.Width}:{_options.Height}," +
                "setsar=1," +
                $"zoompan=z='min(zoom+0.0008,1.12)':d={frames}:s={_options.Width}x{_options.Height}:fps={_options.Fps}";

            if (scene.Transition.Equals(TransitionFade, StringComparison.OrdinalIgnoreCase))
            {
                videoChain += $",fade=t=in:st=0:d={_options.FadeDurationSeconds.ToString("F3", CultureInfo.InvariantCulture)}";
            }

            videoChain += $"[v{i}]";
            filterParts.Add(videoChain);

            // Audio handling: when the scene carries an explicit trim window it
            // plays only that slice of the shared segment mp3 (multi-image per
            // segment); otherwise the whole file is used as before. apad then
            // fills whatever remains of the scene with silence so concat keeps
            // A/V in sync.
            double padDuration;
            string audioChain;

            if (scene.AudioStartSeconds is { } startSeconds
                && scene.AudioEndSeconds is { } endSeconds
                && endSeconds - startSeconds > 0)
            {
                audioChain =
                    $"[{audioInputIndex}:a]" +
                    $"atrim=start={startSeconds.ToString("F3", CultureInfo.InvariantCulture)}" +
                    $":end={endSeconds.ToString("F3", CultureInfo.InvariantCulture)}," +
                    "asetpts=PTS-STARTPTS,";

                padDuration = Math.Max(0, scene.DurationSeconds - (endSeconds - startSeconds));
            }
            else
            {
                audioChain = $"[{audioInputIndex}:a]";
                padDuration = _options.ScenePaddingSeconds;
            }

            filterParts.Add($"{audioChain}apad=pad_dur={padDuration.ToString("F3", CultureInfo.InvariantCulture)}[a{i}]");

            totalDuration += scene.DurationSeconds;
        }

        var concatLabels = string.Concat(
            scenes.Select((_, i) => FormattableString.Invariant($"[v{i}][a{i}]")));

        filterParts.Add($"{concatLabels}concat=n={scenes.Count}:v=1:a=1[vout][aout]");

        arguments.Add("-filter_complex");
        arguments.Add(string.Join(";", filterParts));
        arguments.Add("-map");
        arguments.Add("[vout]");
        arguments.Add("-map");
        arguments.Add("[aout]");
        arguments.Add("-c:v");
        arguments.Add("libx264");
        arguments.Add("-preset");
        arguments.Add("medium");
        arguments.Add("-crf");
        arguments.Add("20");
        arguments.Add("-pix_fmt");
        arguments.Add("yuv420p");
        arguments.Add("-c:a");
        arguments.Add("aac");
        arguments.Add("-b:a");
        arguments.Add("192k");
        arguments.Add("-movflags");
        arguments.Add("+faststart");
        arguments.Add("-shortest");

        // Hard cap on output duration as a safety net against any future graph
        // mistake producing an unbounded stream (see zoompan/-loop note above).
        arguments.Add("-t");
        arguments.Add(totalDuration.ToString("F3", CultureInfo.InvariantCulture));

        arguments.Add(outputFilePath);

        return new FfmpegPlan(arguments, outputFilePath, totalDuration);
    }
}
