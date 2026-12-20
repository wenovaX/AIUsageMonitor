namespace AIUsageMonitor.Services;

internal static class ProviderQuotaSummary
{
    internal const int FiveHourWindow = 5 * 60 * 60;
    internal const int WeeklyWindow = 7 * 24 * 60 * 60;
    private static readonly TimeSpan ResetSoonWindow = TimeSpan.FromHours(1);

    internal static IReadOnlyList<ProviderQuota> OverviewQuotas(ProviderAccount account)
    {
        if (account.Provider != AiProvider.Antigravity)
            return account.Quotas;

        ProviderQuota? shortQuota = null;
        ProviderQuota? weeklyQuota = null;
        ProviderQuota? unspecifiedQuota = null;
        foreach (var quota in account.Quotas)
        {
            if (quota.Scope != "gemini" || quota.Limit <= 0)
                continue;

            switch (quota.WindowDurationSeconds)
            {
                case FiveHourWindow: shortQuota ??= quota; break;
                case WeeklyWindow: weeklyQuota ??= quota; break;
                case null: unspecifiedQuota ??= quota; break;
            }
        }

        if (shortQuota is not null && weeklyQuota is not null)
            return [shortQuota, weeklyQuota];
        return (shortQuota ?? weeklyQuota ?? unspecifiedQuota) is { } single ? [single] : [];
    }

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
            .Where(quota => !AntigravityQuotaRules.IsInternalModel(quota.ModelId) &&
                            !AntigravityQuotaRules.IsInternalModel(quota.Scope))
            .GroupBy(quota => (Scope: IsGemini(quota) ? "gemini" : "non_gemini", quota.WindowDurationSeconds))
            .OrderBy(group => group.Key.Scope == "gemini" ? 0 : 1)
            .ThenBy(group => group.Key.WindowDurationSeconds ?? int.MaxValue)
            .Select(group =>
            {
                // A group is usable only to the remaining level of its most constrained model.
                var limitingQuota = group.OrderBy(quota => quota.Limit - quota.Used)
                    .ThenBy(quota => quota.ResetsAt ?? DateTimeOffset.MaxValue)
                    .First();
                return limitingQuota with { Scope = group.Key.Scope, ModelId = null, Label = null,
                    RequiresCredits = group.All(quota => quota.RequiresCredits == true) ? true :
                        group.All(quota => quota.RequiresCredits == false) ? false : null };
            })
            .GroupBy(quota => quota.Scope)
            .SelectMany(group => group.Any(quota => quota.WindowDurationSeconds.HasValue)
                ? group.Where(quota => quota.WindowDurationSeconds.HasValue) : group)
            .ToArray();

    private static bool IsGemini(ProviderQuota quota) =>
        AntigravityQuotaRules.IsGemini(quota.ModelId, quota.Scope);
}
