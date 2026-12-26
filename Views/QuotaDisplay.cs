using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal static class QuotaDisplay
{
    internal static string Period(ProviderQuota quota) => quota.WindowDurationSeconds.HasValue
        ? WorkspaceGaugeTile.WindowLabel(quota) : quota.Scope == "gemini" ? LocalizationManager.Text("workspace.remaining_mac") : WorkspaceGaugeTile.ScopeLabel(quota);

    internal static string Countdown(ProviderAccount account, IEnumerable<ProviderQuota> windows,
        ProviderQuota quota, DateTimeOffset now)
    {
        if (account.HasError) return "—";
        if (quota.Disabled) return WorkspaceGaugeTile.DisabledWindowLabel(quota, windows);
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
