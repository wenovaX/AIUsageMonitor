using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal readonly record struct SubscriptionDisplay(string Badge, string Detail, Color Ink)
{
    internal static SubscriptionDisplay? For(ProviderAccount? account, DateTimeOffset now)
    {
        // A quota refill or an old billing period cannot predict the current end date.
        if (account is not { HasError: false, RequiresSubscription: false, ApiMetrics: null, SubscriptionUntil: { } end } ||
            end <= now || !ProviderPlans.IsPaid(account.Tier)) return null;

        var local = end.ToLocalTime();
        int days = (local.Date - now.LocalDateTime.Date).Days;
        var badge = days == 0 ? "D-Day" : $"D-{days}";
        var ink = AppPalette.Get(days <= 3 ? "Danger" : days <= 7 ? "Warning" : days <= 14 ? "Accent" : "TextSecondary");
        return new(badge, LocalizationManager.Format("workspace.subscription_until", local.ToString("yyyy-MM-dd HH:mm")), ink);
    }
}
