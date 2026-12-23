namespace AIUsageMonitor.Services;

// Persisted in API projects and account aliases. Value 2 is retired.
internal enum AiProvider { Antigravity = 0, Codex = 1, OpenAiApi = 3, GeminiApi = 4 }

internal static class AiProviderNames
{
    internal static string Label(this AiProvider provider) => provider switch
    {
        AiProvider.OpenAiApi => "OpenAI API",
        AiProvider.GeminiApi => "Gemini API",
        _ => provider.ToString()
    };
}

internal static class ProviderAvailability
{
    public static bool Supports(AiProvider provider) =>
        provider is AiProvider.Codex or AiProvider.Antigravity ||
        (!OperatingSystem.IsMacCatalyst() && provider is AiProvider.OpenAiApi or AiProvider.GeminiApi);

    public static bool Antigravity => Supports(AiProvider.Antigravity);
    public static bool GeminiApi => Supports(AiProvider.GeminiApi);
    public static bool OpenAiApi => Supports(AiProvider.OpenAiApi);
    public static bool AccountFiles => !OperatingSystem.IsMacCatalyst();
}
