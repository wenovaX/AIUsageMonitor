using System.Globalization;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

internal sealed record ProviderAccount(
    AiProvider Provider, string Id, string DisplayName, bool HasError, DateTime? LastUpdated,
    IReadOnlyList<ProviderQuota> Quotas,
    string? Email = null, string? CreditsDisplay = null,
    bool IsRefreshing = false, bool IsRefreshQueued = false, string? PlanDisplay = null,
    bool RequiresSubscription = false, string? Notice = null, ProviderPlanTier Tier = ProviderPlanTier.Unknown,
    ApiCardMetrics? ApiMetrics = null, DateTimeOffset? SubscriptionUntil = null, bool CanCopyKey = false,
    bool AgyLinked = false, bool HasGoogleLogin = false, ProviderDescriptor? Registration = null)
{
    internal bool AgyNeedsRelink { get; init; }
    internal DateTimeOffset CacheExpiresAt { get; init; } = DateTimeOffset.MaxValue;
    internal ProviderDescriptor Descriptor => Registration?.Id == Provider ? Registration : ProviderRegistry.BuiltIn(Provider)
        ?? throw new ArgumentException("Unregistered account provider.");
    internal bool HasCredentialConflict { get; init; }
    internal bool CanReauthenticateCodex { get; init; }
    internal bool CanRefresh => !HasCredentialConflict && Descriptor.CanRefresh;
}

internal static class ProviderAccountCatalog
{
    internal static ProviderAccount Project(ApiProjectAccount account, int index, bool anonymous)
    {
        var culture = CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage);
        var snapshot = account.Snapshot;
        bool openAi = account.Provider == AiProvider.OpenAiApi;
        string requests = snapshot?.Requests?.ToString("N0", culture) ?? "—";
        string cost = snapshot?.Cost is { } total ? $"{total.ToString("N2", culture)} {snapshot.Currency}" : "—";
        string updated = account.last_updated?.ToString("g", culture) ?? "—";
        bool keyOnly = account.IsOpenAiKey || account.GeminiKeyFingerprint is not null;
        var metrics = keyOnly
            ? new ApiCardMetrics(LocalizationManager.Text("api_projects.listed_models"),
                (account.IsOpenAiKey ? snapshot?.OpenAiModels : snapshot?.GeminiModels)?.Length.ToString("N0", culture) ?? "—",
                LocalizationManager.Text("api_projects.updated"), updated)
            : openAi
            ? new ApiCardMetrics(LocalizationManager.Text("api_projects.month_cost"), cost,
                LocalizationManager.Text("api_projects.month_requests"), requests,
                LocalizationManager.Text("api_projects.card_month_cost"))
            : new ApiCardMetrics(LocalizationManager.Text("api_projects.day_requests"), requests,
                LocalizationManager.Text("api_projects.updated"), updated,
                LocalizationManager.Text("api_projects.card_day_requests"));
        return new ProviderAccount(account.Provider, account.id,
            anonymous ? LocalizationManager.Format("api_projects.anonymous", index + 1) :
                keyOnly ? $"{account.Provider.Label()} #{index + 1}" : account.ProjectId,
            account.HasError, account.last_updated, [], Email: anonymous || keyOnly ? null : account.ProjectId,
            IsRefreshing: account.IsRefreshing, IsRefreshQueued: account.IsRefreshQueued,
            Notice: ApiProjectNotice(account, updated, anonymous), ApiMetrics: metrics,
            CanCopyKey: account.Provider == AiProvider.OpenAiApi || keyOnly);
    }

    private static string ApiProjectNotice(ApiProjectAccount account, string updated, bool anonymous)
    {
        var lines = new List<string>();
        if (account.HasError)
            lines.Add(account.LastErrorMessage);
        lines.Add(LocalizationManager.Format("api_projects.updated_at", updated));
        if (account.Snapshot is { Partial: true })
            lines.Add(LocalizationManager.Text("api_projects.partial"));
        if (account.IsOpenAiKey || account.GeminiKeyFingerprint is not null)
        {
            lines.Add(LocalizationManager.Text(account.IsOpenAiKey ? "api_projects.openai_metadata_only" : "api_projects.gemini_metadata_only"));
            // Custom model names can include organization and project identifiers.
            if (!anonymous && (account.IsOpenAiKey ? account.Snapshot?.OpenAiModels : account.Snapshot?.GeminiModels) is { Length: > 0 } names)
            {
                lines.Add("");
                lines.AddRange(names);
            }
        }
        if (!anonymous && account.Snapshot?.Models is { Count: > 0 } models)
        {
            lines.Add("");
            lines.Add(LocalizationManager.Text("api_projects.by_model"));
            var culture = CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage);
            lines.AddRange(models.OrderByDescending(model => model.Value)
                .Select(model => $"{model.Key}  {model.Value.ToString("N0", culture)}"));
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static bool IsCurrentAntigravityQuota(ModelQuotaInfo row, DateTimeOffset now)
    {
#if MACCATALYST
        if (!AntigravityCliStatus.IsWindowQuota(row)) return false;
#endif
        return row.CachedUntil is not { } until || until > now;
    }

    internal static ProviderAccount Project(CloudAccount account, int index, bool anonymous, bool agyLinked,
        DateTimeOffset? at = null, IReadOnlySet<string>? hiddenModels = null)
    {
        var now = at ?? DateTimeOffset.UtcNow;
        var expires = DateTimeOffset.MaxValue;
        bool IncludeAndTrackExpiry(ModelQuotaInfo row)
        {
            if (!IsCurrentAntigravityQuota(row, now) || hiddenModels?.Contains(row.display_name) == true) return false;
            if (row.CachedUntil is { } until && until < expires) expires = until;
            return true;
        }
        var culture = CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage);
        var plan = ProviderPlans.Resolve(AiProvider.Antigravity, account.plan_type);
        return new ProviderAccount(
            AiProvider.Antigravity, account.id, account.GetDisplayName(anonymous, index), account.HasError, account.last_updated,
            ProviderQuotaSummary.SummarizeAntigravity(account.quotas
                .Where(IncludeAndTrackExpiry)
                .Select(ProviderQuota.FromAntigravity), plan.Tier),
            Email: anonymous ? null : ReadEmail(account.email),
#if MACCATALYST
            CreditsDisplay: account.HasGoogleLogin && account.HasCreditBalance && !account.CreditsStale
                ? account.credits.ToString("N2", culture) : null,
#else
            CreditsDisplay: account.HasCreditBalance
                ? account.credits.ToString("N2", culture) + (account.CreditsStale ? " · " + LocalizationManager.Text("workspace.credits_stale") : "")
                : "—",
#endif
            IsRefreshing: account.IsRefreshing,
            IsRefreshQueued: account.IsRefreshQueued,
            PlanDisplay: plan.Display, Tier: plan.Tier, AgyLinked: agyLinked, HasGoogleLogin: account.HasGoogleLogin)
        {
            AgyNeedsRelink = account.AgyNeedsRelink,
            HasCredentialConflict = account.HasCredentialConflict,
            CacheExpiresAt = expires
        };
    }

    // Anonymous cards hide Email. Eligibility still comes from the original account.
    internal static bool CanReauthenticateCodex(CodexAccount account) =>
        !account.HasCredentialConflict && !string.IsNullOrWhiteSpace(account.email);

    internal static ProviderAccount Project(CodexAccount account, int index, bool anonymous)
    {
        var quotas = new List<ProviderQuota>();
        if (account.PrimaryWindowSeconds.HasValue || account.PrimaryResetAt > 0 || account.primaryUsedPercent > 0)
        {
            quotas.Add(new("primary", account.primaryUsedPercent, 100,
                FromUnix(account.PrimaryResetAt), Label: GetCodexLabel(account.PrimaryWindowSeconds, account.primaryWindowLabel),
                WindowDurationSeconds: account.PrimaryWindowSeconds));
        }
        if (account.HasSecondaryWindow && (account.SecondaryWindowSeconds.HasValue ||
            account.SecondaryResetAt > 0 || account.secondaryUsedPercent > 0))
        {
            quotas.Add(new("secondary", account.secondaryUsedPercent, 100,
                FromUnix(account.SecondaryResetAt), Label: GetCodexLabel(account.SecondaryWindowSeconds, account.secondaryWindowLabel),
                WindowDurationSeconds: account.SecondaryWindowSeconds));
        }
        var plan = ProviderPlans.Resolve(AiProvider.Codex, account.plan_type);
        return new ProviderAccount(AiProvider.Codex, account.id, account.GetDisplayName(anonymous, index), account.HasError,
            account.last_updated, quotas, Email: anonymous ? null : ReadEmail(account.email),
            CreditsDisplay: account.CreditsDisplay, IsRefreshing: account.IsRefreshing,
            IsRefreshQueued: account.IsRefreshQueued, PlanDisplay: plan.Display,
            RequiresSubscription: account.IsTrialExpired, Notice: account.PromoMessage,
            Tier: plan.Tier, SubscriptionUntil: account.SubscriptionUntil)
        {
            CanReauthenticateCodex = CanReauthenticateCodex(account),
            HasCredentialConflict = account.HasCredentialConflict
        };
    }

    private static string? ReadEmail(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Contains('@') ? value.Trim() : null;

    private static DateTimeOffset? FromUnix(long value) =>
        value is > 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(value) : null;

    private static string? GetCodexLabel(int? duration, string savedLabel)
    {
        if (duration is { } seconds)
            return seconds == QuotaWindows.WeeklyWindow
                ? LocalizationManager.Text("codex.weekly")
                : CodexApiService.FormatWindowName(seconds);

        return string.Equals(savedLabel, "Weekly", StringComparison.OrdinalIgnoreCase)
            ? LocalizationManager.Text("codex.weekly")
            : savedLabel;
    }
}
