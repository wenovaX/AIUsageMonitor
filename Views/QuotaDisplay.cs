using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal static class QuotaDisplay
{
    internal static string DisabledWindowLabel(ProviderQuota quota, IEnumerable<ProviderQuota> windows) =>
        LocalizationManager.Text(ProviderQuotaSummary.IsDisabledWithExhaustedWeek(quota, windows)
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

    public static string RemainingLabel(ProviderQuota quota, bool unavailable = false,
        IEnumerable<ProviderQuota>? windows = null)
    {
        if (!unavailable && windows != null && ProviderQuotaSummary.IsDisabledWithExhaustedWeek(quota, windows))
            return string.Empty;
        if (unavailable || quota.Limit <= 0)
            return "—";

        var remaining = Math.Clamp(quota.Limit - quota.Used, 0, quota.Limit);
        return remaining is > 0 and < 1 ? "<1%" : $"{remaining:0}%";
    }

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
            var scope = ScopeLabel(quota);
            var period = Period(quota);
            if (families != null && quota.WindowDurationSeconds.HasValue) period = $"{scope} · {period}";
            // Antigravity has independent model families. Only compare limits in this family.
            var windows = families?[quota.Scope] ?? account.Quotas;
            string countdown = Countdown(account, windows, quota, now);
            string remaining = RemainingLabel(quota, account.HasError, windows);
            yield return (period, countdown, remaining);
        }
    }

    internal static string Period(ProviderQuota quota) => quota.WindowDurationSeconds.HasValue
        ? WindowLabel(quota) : quota.Scope == "gemini" ? LocalizationManager.Text("workspace.remaining_mac") : ScopeLabel(quota);

    internal static string Countdown(ProviderAccount account, IEnumerable<ProviderQuota> windows,
        ProviderQuota quota, DateTimeOffset now)
    {
        if (account.HasError) return "—";
        if (quota.Disabled) return DisabledWindowLabel(quota, windows);
        if (quota.CachedUntil is { } until)
            return LocalizationManager.Text(until > now ? "workspace.quota_cached" : "workspace.reset_due_mac");
        if (quota.Limit <= 0) return LocalizationManager.Text("workspace.missing_window_mac");
        if (quota.ResetsAt is not { } reset) return "—";
        var wait = reset - now;
        if (wait <= TimeSpan.Zero) return LocalizationManager.Text("workspace.reset_due_mac");
        // Only the last blocking window can indicate when the account is usable.
        bool ready = QuotaPolicy.IsQuotaExhausted(quota) && !account.RequiresSubscription &&
            !windows.Any(q => QuotaPolicy.IsQuotaExhausted(q) && (q.ResetsAt is null || q.ResetsAt > reset));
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
