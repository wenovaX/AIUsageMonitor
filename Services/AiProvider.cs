namespace AIUsageMonitor.Services;

internal enum AiProvider { Antigravity, Codex, Cursor, OpenAiApi, GeminiApi }

internal static class AiProviderNames
{
    internal static string Label(this AiProvider provider) => provider switch
    {
        AiProvider.OpenAiApi => "OpenAI API",
        AiProvider.GeminiApi => "Gemini API",
        _ => provider.ToString()
    };
}
