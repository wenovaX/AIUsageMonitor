using static AIUsageMonitor.Services.QuotaWindows;

namespace AIUsageMonitor.Services;

internal sealed record ProviderQuota(
    string Scope, double Used, double Limit, DateTimeOffset? ResetsAt,
    string? ModelId = null, string? Label = null, int? WindowDurationSeconds = null, bool? RequiresCredits = null,
    bool Disabled = false)
{
    internal static ProviderQuota FromAntigravity(AIUsageMonitor.Models.ModelQuotaInfo quota) =>
        new(quota.display_name, quota.Disabled ? 0 : 100 - quota.RemainingPercent, quota.Disabled ? 0 : 100,
            quota.Disabled ? null : quota.ResetAt, quota.ModelId,
            WindowDurationSeconds: quota.WindowDurationSeconds, RequiresCredits: quota.RequiresCredits,
            Disabled: quota.Disabled);
}


internal static class ProviderQuotaSummary
{
    internal static DateTimeOffset? NextReset(IReadOnlyList<ProviderQuota> quotas, DateTimeOffset checkedThrough)
    {
        DateTimeOffset? next = null;
        for (int i = 0; i < quotas.Count; i++)
        {
            var q = quotas[i];
            if (!q.Disabled && q.Limit > 0 && q.ResetsAt is { } reset && reset > checkedThrough &&
                (next == null || reset < next)) next = reset;
        }
        return next;
    }

    internal static bool IsDisabledWithExhaustedWeek(ProviderQuota quota, IEnumerable<ProviderQuota> windows) =>
        quota.Disabled && quota.WindowDurationSeconds == FiveHourWindow &&
        windows.Any(q => q.Scope == quota.Scope && q.WindowDurationSeconds == WeeklyWindow &&
            !q.Disabled && q.Limit > 0 && q.Used >= q.Limit);

    internal static IReadOnlyList<ProviderQuota> OverviewQuotas(ProviderAccount account)
    {
        if (account.Provider != AiProvider.Antigravity)
            return account.Quotas;

        ProviderQuota? shortQuota = null;
        ProviderQuota? weeklyQuota = null;
        ProviderQuota? unspecifiedQuota = null;
        foreach (var quota in account.Quotas)
        {
            if (quota.Scope != "gemini" || (quota.Limit <= 0 && !quota.Disabled))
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

    // Shrink the time marker toward the percentage as the reset approaches.
    internal static float RemainingRefillFraction(ProviderQuota quota, DateTimeOffset now)
    {
        if (quota.Disabled || quota.Limit <= 0 || quota.Used <= 0 ||
            quota.ResetsAt is not { } reset || reset <= now ||
            quota.WindowDurationSeconds is not > 0) return 0;
        double fraction = (reset - now).TotalSeconds / quota.WindowDurationSeconds.Value;
        return fraction <= 1 ? (float)fraction : 0;
    }

    // Use the leading unit of the detailed countdown, including its rounding at rollover.
    internal static string? RefillLabel(ProviderQuota quota, DateTimeOffset now)
    {
        if (RemainingRefillFraction(quota, now) <= 0) return null;
        var wait = quota.ResetsAt!.Value - now;
        int minutes = (int)Math.Ceiling(wait.TotalMinutes);
        int hours = (int)Math.Ceiling(wait.TotalHours);
        if (hours >= 2400) return null;
        return minutes >= 1440 ? FormattableString.Invariant($"{hours / 24}d")
            : minutes >= 60 ? FormattableString.Invariant($"{minutes / 60}h")
            : FormattableString.Invariant($"{minutes}m");
    }

    internal static float RefillStrength(ProviderQuota quota) =>
        quota.Disabled || quota.Limit <= 0 ? 0 : MathF.Pow((float)Math.Clamp(quota.Used / quota.Limit, 0, 1), 1.5f);

    internal static float? RefillPulseProgress(ProviderQuota quota, DateTimeOffset now)
    {
        if (quota.Disabled || quota.Limit <= 0 || quota.Used <= 0 ||
            quota.ResetsAt is not { } reset || reset <= now || quota.WindowDurationSeconds is not > 0)
            return null;

        var threshold = quota.WindowDurationSeconds switch
        {
            WeeklyWindow => WeeklyPulse,
            >= ShortestMonth and <= LongestMonth => MonthlyPulse,
            _ => ResetSoonWindow
        };
        var remaining = reset - now;
        return remaining <= threshold ? (float)(1 - remaining / threshold) : null;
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

    public static IReadOnlyList<ProviderQuota> SummarizeAntigravity(IEnumerable<ProviderQuota> quotas,
        ProviderPlanTier tier = ProviderPlanTier.Unknown) =>
        quotas
            .Where(quota => !AntigravityQuotaRules.IsInternalModel(quota.ModelId) &&
                            !AntigravityQuotaRules.IsInternalModel(quota.Scope))
            .GroupBy(quota => (Scope: IsGemini(quota) ? "gemini" : "non_gemini", quota.WindowDurationSeconds))
            .OrderBy(group => group.Key.Scope == "gemini" ? 0 : 1)
            .ThenBy(group => group.Key.WindowDurationSeconds ?? int.MaxValue)
            .Select(group =>
            {
                // A group is usable only to the remaining level of its most constrained model.
                var limitingQuota = group.OrderBy(quota => quota.Disabled)
                    .ThenBy(quota => quota.Limit - quota.Used)
                    .ThenBy(quota => quota.ResetsAt ?? DateTimeOffset.MaxValue)
                    .First();
                return limitingQuota with { Scope = group.Key.Scope, ModelId = null, Label = null,
                    RequiresCredits = group.All(quota => quota.RequiresCredits == true) ? true :
                        group.All(quota => quota.RequiresCredits == false) ? false : null };
            })
            .GroupBy(quota => quota.Scope)
            .SelectMany(group => group.Any(quota => quota.WindowDurationSeconds.HasValue)
                ? group.Where(quota => quota.WindowDurationSeconds.HasValue) : group)
            // Starter has one weekly Gemini allowance. Only use this fallback
            // after preferring reported windows, never for external or paid quotas.
            .Select(q => tier == ProviderPlanTier.Free && q is { Scope: "gemini", WindowDurationSeconds: null }
                ? q with { WindowDurationSeconds = WeeklyWindow } : q)
            .ToArray();

    private static bool IsGemini(ProviderQuota quota) =>
        AntigravityQuotaRules.IsGemini(quota.ModelId, quota.Scope);
}
