using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal static class QuotaDisplay
{
    // A reset invalidates just this reading. It does not tell us the next balance.
    internal static bool IsResetDue(ProviderQuota quota, DateTimeOffset now) =>
        !quota.Disabled && quota.Limit > 0 && (quota.ResetsAt <= now || quota.CachedUntil <= now);

    private static bool DisabledByWeek(ProviderQuota quota, IEnumerable<ProviderQuota> windows, DateTimeOffset now) =>
        ProviderQuotaSummary.IsDisabledWithExhaustedWeek(quota, windows.Where(q => !IsResetDue(q, now)));

    internal static string DisabledWindowLabel(ProviderQuota quota, IEnumerable<ProviderQuota> windows, DateTimeOffset now) =>
        LocalizationManager.Text(DisabledByWeek(quota, windows, now)
            ? "workspace.weekly_exhausted_mac" : "workspace.disabled_window_mac");

    internal static string WindowLabel(ProviderQuota quota) => quota.WindowDurationSeconds switch
    {
        QuotaWindows.FiveHourWindow => "5h",
        QuotaWindows.WeeklyWindow => LocalizationManager.Text("codex.weekly"),
        int seconds => CodexApiService.FormatWindowName(seconds),
        _ => ""
    };

    public static string ScopeLabel(ProviderQuota quota) =>
        quota.Label ?? (quota.Scope switch
        {
            "gemini" => "Gemini",
            "non_gemini" => LocalizationManager.Text("workspace.non_gemini"),
            "primary" => LocalizationManager.Text("workspace.primary_quota"),
            "secondary" => LocalizationManager.Text("workspace.secondary_quota"),
            _ => quota.Scope
        });

    public static string RemainingLabel(ProviderQuota quota, DateTimeOffset now, bool unavailable = false,
        IEnumerable<ProviderQuota>? windows = null)
    {
        if (!unavailable && (IsResetDue(quota, now) || quota.Disabled && windows != null && DisabledByWeek(quota, windows, now)))
            return string.Empty;
        if (unavailable || quota.Limit <= 0)
            return "—";

        var remaining = Math.Clamp(quota.Limit - quota.Used, 0, quota.Limit);
        return remaining is > 0 and < 1 ? "<1%" : $"{remaining:0}%";
    }

    internal static string CompactRemaining(IReadOnlyList<ProviderQuota> windows, DateTimeOffset now) =>
        string.Join(" / ", windows.Select(q => IsResetDue(q, now)
            ? LocalizationManager.Text("workspace.reset_due_mac")
            : RemainingLabel(q, now, windows: windows)).Where(label => label.Length != 0));

    private static string PeriodWithScope(ProviderQuota quota) =>
        quota.Scope is "gemini" or "non_gemini" && quota.WindowDurationSeconds.HasValue
            ? $"{ScopeLabel(quota)} · {WindowLabel(quota)}"
            : quota.WindowDurationSeconds.HasValue ? WindowLabel(quota) : ScopeLabel(quota);

    internal static string DescribeWindow(ProviderQuota quota, string remaining, string countdown) =>
        remaining.Length == 0 ? $"{PeriodWithScope(quota)} {countdown}" : $"{PeriodWithScope(quota)} {remaining} {countdown}";

    internal static void AppendMenuAccount(List<string> lines, ProviderAccount account, string name,
        string? status, DateTimeOffset now)
    {
        var title = string.Join("   ·   ", new[] { account.Descriptor.Label, name, account.PlanDisplay, status }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        lines.Add("#" + title);
        if (account.Quotas.Count == 0)
            lines.Add(" " + LocalizationManager.Text(account.Provider == AiProvider.Antigravity &&
                !account.AgyLinked ? "workspace.agy_required" : "workspace.no_snapshot"));
        foreach (var (period, countdown, remaining) in MenuQuotas(account, now))
            lines.Add($"={period}\t{countdown}\t{remaining}");
    }

    internal static IEnumerable<(string Period, string Countdown, string Remaining)> MenuQuotas(
        ProviderAccount account, DateTimeOffset now)
    {
        var families = account.Provider == AiProvider.Antigravity
            ? account.Quotas.ToLookup(q => q.Scope) : null;
        foreach (var quota in account.Quotas)
        {
            var period = PeriodWithScope(quota);
            // Antigravity has independent model families. Only compare limits in this family.
            var windows = families?[quota.Scope] ?? account.Quotas;
            string countdown = Countdown(account, windows, quota, now);
            string remaining = RemainingLabel(quota, now, account.HasError, windows);
            yield return (period, countdown, remaining);
        }
    }

    internal static string Period(ProviderQuota quota) => quota.WindowDurationSeconds.HasValue
        ? WindowLabel(quota) : quota.Scope == "gemini" ? LocalizationManager.Text("workspace.remaining_mac") : ScopeLabel(quota);

    internal static string Countdown(ProviderAccount account, IEnumerable<ProviderQuota> windows,
        ProviderQuota quota, DateTimeOffset now, bool compact = false)
    {
        if (account.HasError) return "—";
        if (quota.Disabled) return DisabledWindowLabel(quota, windows, now);
        if (IsResetDue(quota, now)) return LocalizationManager.Text("workspace.reset_due_mac");
        if (quota.CachedUntil.HasValue) return LocalizationManager.Text("workspace.quota_cached");
        if (quota.Limit <= 0) return LocalizationManager.Text("workspace.missing_window_mac");
        if (quota.ResetsAt is not { } reset) return "—";
        var wait = reset - now;
        // Compact cards already show the balance. Reserve "Ready in" for the
        // last blocking window in roomier views so both time units fit the card.
        bool ready = !compact && QuotaPolicy.IsQuotaExhausted(quota) && !account.RequiresSubscription &&
            !windows.Any(q => !IsResetDue(q, now) && QuotaPolicy.IsQuotaExhausted(q) && (q.ResetsAt is null || q.ResetsAt > reset));
        int minutes = (int)Math.Ceiling(wait.TotalMinutes);
        int hours = (int)Math.Ceiling(wait.TotalHours);
        string duration = minutes switch
        {
            >= 1440 when hours % 24 == 0 => LocalizationManager.Format("workspace.whole_days_mac", hours / 24),
            >= 1440 => LocalizationManager.Format("workspace.days_mac", hours / 24, hours % 24),
            >= 60 when minutes % 60 == 0 => LocalizationManager.Format("workspace.whole_hours_mac", minutes / 60),
            >= 60 => LocalizationManager.Format("workspace.hours_mac", minutes / 60, minutes % 60),
            _ => LocalizationManager.Format("workspace.minutes_mac", minutes)
        };
        return LocalizationManager.Format(ready ? "workspace.available_mac" : "workspace.reset_in_mac", duration);
    }
}
