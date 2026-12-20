namespace AIUsageMonitor.Services;

internal static class AntigravityQuotaRules
{
    internal static bool IsGemini(string? id, string name)
    {
        if (id == "agy-external") return false;
        if (id == "agy-gemini") return true;
        var normalized = name.Replace("-", "").Replace("_", "").Replace(" ", "");
        return !normalized.Contains("nongemini", StringComparison.OrdinalIgnoreCase) &&
            (id?.Contains("gemini", StringComparison.OrdinalIgnoreCase) == true ||
             normalized.Contains("gemini", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsInternalModel(string? value) =>
        value?.Split('/')[^1] is { } name &&
        (name.StartsWith("chat_", StringComparison.OrdinalIgnoreCase) ||
         name.StartsWith("tab_", StringComparison.OrdinalIgnoreCase));
}
