namespace AIUsageMonitor.Services;

internal static class ProviderQuotaSummary
{
    private static readonly TimeSpan ResetSoonWindow = TimeSpan.FromHours(1);

    public static TimeSpan? TimeUntilUsableReset(ProviderQuota quota, DateTimeOffset now)
    {
        if (quota.Limit <= 0 || quota.Used >= quota.Limit)
            return null;

        return TimeUntilReset(quota, now);
    }

    public static TimeSpan? TimeUntilRefillReset(ProviderQuota quota, DateTimeOffset now)
    {
        if (quota.Limit <= 0 || quota.Used < quota.Limit)
            return null;

        return TimeUntilReset(quota, now);
    }

    private static TimeSpan? TimeUntilReset(ProviderQuota quota, DateTimeOffset now)
    {
        if (quota.ResetsAt is not { } reset)
            return null;

        var remaining = reset - now;
        return remaining > TimeSpan.Zero && remaining <= ResetSoonWindow ? remaining : null;
    }

    public static IReadOnlyList<ProviderQuota> SummarizeAntigravity(IEnumerable<ProviderQuota> quotas) =>
        quotas
            .Where(quota => !IsInternal(quota.ModelId) && !IsInternal(quota.Scope))
            .GroupBy(quota => IsGemini(quota) ? "gemini" : "non_gemini")
            .OrderBy(group => group.Key == "gemini" ? 0 : 1)
            .Select(group =>
            {
                // A group is usable only to the remaining level of its most constrained model.
                var limitingQuota = group.OrderBy(quota => quota.Limit - quota.Used)
                    .ThenBy(quota => quota.ResetsAt ?? DateTimeOffset.MaxValue)
                    .First();
                return limitingQuota with { Scope = group.Key, ModelId = null, Label = null };
            })
            .ToArray();

    private static bool IsGemini(ProviderQuota quota) =>
        quota.ModelId?.Contains("gemini", StringComparison.OrdinalIgnoreCase) == true ||
        quota.Scope.Contains("gemini", StringComparison.OrdinalIgnoreCase);

    private static bool IsInternal(string? value) =>
        value?.Split('/')[^1] is { } name &&
        (name.StartsWith("chat_", StringComparison.OrdinalIgnoreCase) ||
         name.StartsWith("tab_", StringComparison.OrdinalIgnoreCase));
}
