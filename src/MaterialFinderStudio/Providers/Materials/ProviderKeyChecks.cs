namespace MaterialFinderStudio.Providers.Materials;

/// <summary>
/// Shared check for provider API keys that are obvious placeholders.
/// Call sites are still responsible for their own null/whitespace handling.
/// </summary>
public static class ProviderKeyChecks
{
    public static bool IsPlaceholder(string apiKey)
        => apiKey.Contains("YOUR_", StringComparison.OrdinalIgnoreCase);
}
