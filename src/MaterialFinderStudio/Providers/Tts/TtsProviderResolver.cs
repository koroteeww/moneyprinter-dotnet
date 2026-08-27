using MaterialFinderStudio.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MaterialFinderStudio.Providers.Tts;

public interface ITtsProviderResolver
{
    /// <summary>
    /// Returns the enabled provider per the Tts:Provider configuration value,
    /// or null when TTS is disabled (empty config) or no registered provider
    /// matches the configured name.
    /// </summary>
    ITtsProvider? Resolve();
}

public sealed class TtsProviderResolver : ITtsProviderResolver
{
    private readonly IEnumerable<ITtsProvider> _providers;
    private readonly TtsOptions _options;
    private readonly ILogger<TtsProviderResolver> _logger;

    public TtsProviderResolver(
        IEnumerable<ITtsProvider> providers,
        IOptions<TtsOptions> options,
        ILogger<TtsProviderResolver> logger)
    {
        _providers = providers;
        _options = options.Value;
        _logger = logger;
    }

    public ITtsProvider? Resolve()
    {
        var configuredName = _options.Provider?.Trim();

        if (string.IsNullOrEmpty(configuredName))
        {
            _logger.LogDebug("TTS is disabled: Tts:Provider is empty");
            return null;
        }

        var match = _providers.FirstOrDefault(p =>
            string.Equals(p.ProviderName, configuredName, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            var registered = string.Join(", ", _providers.Select(p => p.ProviderName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
            _logger.LogWarning(
                "TTS provider '{ConfiguredProvider}' is configured but not registered. Registered providers: [{RegisteredProviders}]. TTS calls will fail until this is fixed.",
                configuredName,
                registered);
            return null;
        }

        _logger.LogDebug("Resolved TTS provider '{ProviderName}'", match.ProviderName);
        return match;
    }
}
