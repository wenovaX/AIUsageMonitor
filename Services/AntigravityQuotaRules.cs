namespace AIUsageMonitor.Services;

internal static class AntigravityQuotaRules
{
    // A disabled 5h row explains a blocked window. An isolated disabled row
    // must not displace an otherwise usable API snapshot for that family.
    internal static IReadOnlyList<Models.ModelQuotaInfo> UsableWindows(IReadOnlyList<Models.ModelQuotaInfo> rows) =>
        rows.Where(row => !row.Disabled || rows.Any(other => !other.Disabled &&
            other.ModelId == row.ModelId && other.WindowDurationSeconds != row.WindowDurationSeconds)).ToArray();

    internal static bool IsGemini(string? id, string name)
    {
        if (id == "agy-external") return false;
        if (id == "agy-gemini") return true;
        var normalized = name.Replace("-", "").Replace("_", "").Replace(" ", "");
        return !normalized.Contains("nongemini", StringComparison.OrdinalIgnoreCase) &&
            (id?.Contains("gemini", StringComparison.OrdinalIgnoreCase) == true ||
             normalized.Contains("gemini", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsInternalModel(string? value)
    {
        var path = value.AsSpan();
        var name = path[(path.LastIndexOf('/') + 1)..];
        return name.StartsWith("chat_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("tab_", StringComparison.OrdinalIgnoreCase);
    }
}
