using System.Globalization;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

internal enum QuotaUnit { Percent, Requests }
internal sealed record ProviderQuota(
    string Scope, double Used, double Limit, QuotaUnit Unit, DateTimeOffset? ResetsAt,
    string? ModelId = null, string? Label = null, int? WindowDurationSeconds = null, bool? RequiresCredits = null);
internal sealed record ProviderContext(string? Name, double UsedPercent, DateTimeOffset? ResetsAt, bool HitLimit);
internal sealed record ProviderAccount(
    AiProvider Provider, string Id, string DisplayName, bool HasError, DateTime? LastUpdated,
    IReadOnlyList<ProviderQuota> Quotas, ProviderContext? Context = null,
    string? Email = null, string? CreditsDisplay = null,
    bool IsRefreshing = false, bool IsRefreshQueued = false, string? PlanDisplay = null,
    bool RequiresSubscription = false, string? Notice = null, ProviderPlanTier Tier = ProviderPlanTier.Unknown,
    ApiCardMetrics? ApiMetrics = null);

internal static class ProviderAccountCatalog
{
    public static IReadOnlyList<ProviderAccount> Read(
        IEnumerable<CloudAccount> antigravity, IEnumerable<CodexAccount> codex, IEnumerable<CursorAccount> cursor,
        bool anonymous)
    {
        var accounts = new List<ProviderAccount>();
        var culture = CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage);
        accounts.AddRange(antigravity.Select(account => new ProviderAccount(
            AiProvider.Antigravity, account.id, account.DisplayName, account.HasError, account.last_updated,
            ProviderQuotaSummary.SummarizeAntigravity(account.quotas.Select(quota => new ProviderQuota(
                quota.display_name, 100 - quota.RemainingPercent, 100, QuotaUnit.Percent, quota.ResetAt, quota.ModelId, WindowDurationSeconds: quota.WindowDurationSeconds,
                RequiresCredits: quota.RequiresCredits))),
            Email: anonymous ? null : ReadEmail(account.email),
            CreditsDisplay: account.CreditsReported ?? (account.credits != 0)
                ? account.credits.ToString("N2", culture) + (account.CreditsStale ? " · " + LocalizationManager.Text("workspace.credits_stale") : "")
                : "—",
            IsRefreshing: account.IsRefreshing,
            IsRefreshQueued: account.IsRefreshQueued,
            PlanDisplay: account.PlanDisplay,
            Tier: ProviderPlans.Classify(AiProvider.Antigravity, account.PlanDisplay))));

        accounts.AddRange(codex.Select(account =>
        {
            var quotas = new List<ProviderQuota>();
            if (account.PrimaryWindowSeconds.HasValue || account.PrimaryResetAt > 0 || account.primaryUsedPercent > 0)
            {
                quotas.Add(new("primary", account.primaryUsedPercent, 100, QuotaUnit.Percent,
                    FromUnix(account.PrimaryResetAt), Label: GetCodexLabel(account.PrimaryWindowSeconds, account.primaryWindowLabel)));
            }
            if (account.HasSecondaryWindow && (account.SecondaryWindowSeconds.HasValue ||
                account.SecondaryResetAt > 0 || account.secondaryUsedPercent > 0))
            {
                quotas.Add(new("secondary", account.secondaryUsedPercent, 100, QuotaUnit.Percent,
                    FromUnix(account.SecondaryResetAt), Label: GetCodexLabel(account.SecondaryWindowSeconds, account.secondaryWindowLabel)));
            }
            return new ProviderAccount(AiProvider.Codex, account.id, account.DisplayName, account.HasError,
                account.last_updated, quotas, Email: anonymous ? null : ReadEmail(account.email),
                CreditsDisplay: account.CreditsDisplay, IsRefreshing: account.IsRefreshing,
                IsRefreshQueued: account.IsRefreshQueued, PlanDisplay: account.PlanDisplay,
                RequiresSubscription: account.IsTrialExpired, Notice: account.PromoMessage,
                Tier: ProviderPlans.Classify(AiProvider.Codex, account.plan_type));
        }));

        accounts.AddRange(cursor.Select((account, index) => new ProviderAccount(
            AiProvider.Cursor, account.id, anonymous ? $"Account {index + 1}" : account.DisplayName,
            account.HasError, account.last_updated,
            account.last_updated.HasValue
                ? [new("monthly", account.monthly_used, account.monthly_limit, QuotaUnit.Requests, ToOffset(account.monthly_reset_date))]
                : [],
            Context: account.context_usage_percent > 0 || account.context_bottom_hit ||
                     !string.IsNullOrWhiteSpace(account.context_composer_name)
                ? new(anonymous ? null : account.context_composer_name, account.context_usage_percent,
                    ToOffset(account.context_reset_date), account.context_bottom_hit)
                : null,
            Email: anonymous ? null : ReadEmail(account.email) ?? ReadEmail(account.login_email),
            IsRefreshing: account.IsRefreshing, IsRefreshQueued: account.IsRefreshQueued,
            PlanDisplay: LocalizationManager.Text("workspace.monthly_short"))));
        return accounts;
    }

    private static string? ReadEmail(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Contains('@') ? value.Trim() : null;

    private static DateTimeOffset? FromUnix(long value) =>
        value is > 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(value) : null;

    private static DateTimeOffset? ToOffset(DateTime? value) =>
        value.HasValue ? new DateTimeOffset(value.Value) : null;

    private static string? GetCodexLabel(int? duration, string savedLabel)
    {
        if (duration is { } seconds)
            return seconds == 604800
                ? LocalizationManager.Text("codex.weekly")
                : CodexApiService.FormatWindowName(seconds);

        return string.Equals(savedLabel, "Weekly", StringComparison.OrdinalIgnoreCase)
            ? LocalizationManager.Text("codex.weekly")
            : savedLabel;
    }
}
