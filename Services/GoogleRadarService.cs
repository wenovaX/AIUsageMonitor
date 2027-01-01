using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

public class GoogleRadarService
{
    private readonly GoogleApiService _googleApi;
    private readonly OAuthService _oauthService;

    public GoogleRadarService(GoogleApiService googleApi, OAuthService oauthService)
    {
        _googleApi = googleApi;
        _oauthService = oauthService;
    }

    public Task<TokenResponse> AuthorizeAsync(CancellationToken token) =>
        _oauthService.AuthorizeAsync(_googleApi, token);

    public Task<UserInfo> GetUserInfoAsync(string accessToken, CancellationToken token = default) =>
        _googleApi.GetUserInfoAsync(accessToken, token);

    internal static bool NeedsCliCredits(string? plan, double? credits) =>
        !credits.HasValue && ProviderPlans.Resolve(AiProvider.Antigravity, plan).Tier
            is ProviderPlanTier.Pro or ProviderPlanTier.Ultra;

    internal static bool NeedsCreditsAfterLink(CloudAccount account) =>
        account.HasGoogleLogin && NeedsCliCredits(account.plan_type,
            account.HasCreditBalance && !account.CreditsStale ? account.credits : null);

    public async Task UpdateAccountDataAsync(CloudAccount account, CancellationToken cancellationToken = default,
        Lazy<Task<string?>>? batchLogin = null, int attempt = 1)
    {
        if (account.HasCredentialConflict) throw new InvalidOperationException("Login ownership conflict.");
#if MACCATALYST
        var (id, email) = (account.id, account.email);
        // The Google account supplies plan and credits only. Quota windows come from agy.
        // The CLI and Google use independent credentials. Overlap their I/O,
        // then commit both results on the UI thread after identity validation.
        var previousPlan = account.plan_type;
        var metadata = GoogleAccountMetadata.FetchAsync(_googleApi, account, cancellationToken);
        var quotas = ReadCliQuotasAsync(id, email, cancellationToken, account.HasGoogleLogin ? RequestCredits : null);
        async Task<bool> RequestCredits()
        {
            var info = await metadata.ConfigureAwait(false);
            return NeedsCliCredits(info.Plan ?? previousPlan, info.Credits);
        }
        try { await Task.WhenAll(quotas, metadata); }
        catch when (quotas.IsFaulted && !cancellationToken.IsCancellationRequested)
        {
            // A network error is not a sign-out. Check the marker only on failure.
            var linked = await Task.Run(() => AntigravityProfiles.Current.IsLinked(id), cancellationToken);
            if (!cancellationToken.IsCancellationRequested && id == account.id && email == account.email)
                account.AgyLinked = linked;
            throw;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (id != account.id || !string.Equals(email, account.email, StringComparison.OrdinalIgnoreCase))
            throw new OperationCanceledException("Account changed during refresh.", cancellationToken);
        var (usage, cliCredits) = await quotas;
        account.AgyLinked = true;
        var windows = AntigravityQuotaRules.UsableWindows(usage);
        bool hasUsage = windows.Any(q => q.ModelId == "agy-gemini" && AntigravityCliStatus.IsWindowQuota(q));
        if (!hasUsage && account.quotas.Any(q => q.ModelId == "agy-gemini"))
            throw new InvalidOperationException(Localization.LocalizationManager.Text("errors.agy_refresh"));

        var info = await metadata;
        (info with { Credits = info.Credits ?? cliCredits }).ApplyTo(account);
        if (hasUsage)
        {
            account.UpdateQuotas(windows.Where(AntigravityCliStatus.IsWindowQuota));
            account.last_updated = DateTime.Now;
        }
#else
        var timing = new AntigravityTiming(attempt);
        try
        {
            await UpdateWindowsAsync(account, cancellationToken, batchLogin, timing).ConfigureAwait(false);
            timing.Completed = true;
        }
        finally
        {
            timing.Finish(cancellationToken.IsCancellationRequested);
#if WINDOWS
            SessionLog.Record(SessionEvent.AgyTiming, timing: timing);
#endif
        }
#endif
    }

#if MACCATALYST
    internal async Task UpdateMetadataAsync(CloudAccount account, CancellationToken token)
    {
        var result = await GoogleAccountMetadata.FetchAsync(_googleApi, account, token, justAuthorized: true);
        token.ThrowIfCancellationRequested();
        result.ApplyTo(account);
    }

    private static async Task<AgyUsageSnapshot> ReadCliQuotasAsync(
        string id, string email, CancellationToken token, Func<Task<bool>>? requestCredits)
    {
        // Missing, unreadable or changed profiles must require relinking on Mac.
        try
        {
            return await Task.Run(() => AntigravityProfiles.Current.ReadOnWorkerAsync(id, email, token,
                requestCredits: requestCredits), token);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or FormatException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(Localization.LocalizationManager.Text("errors.agy_refresh"), ex);
        }
    }
#else
    private async Task UpdateWindowsAsync(CloudAccount account, CancellationToken cancellationToken,
        Lazy<Task<string?>>? batchLogin, AntigravityTiming timing)
    {
        var (id, email) = (account.id, account.email);
        TokenResponse? tokens = null;
        if (!string.IsNullOrWhiteSpace(account.refresh_token))
        {
            using var auth = timing.Measure(AgyStage.Auth);
            try { tokens = await _googleApi.RefreshTokenAsync(account.refresh_token, cancellationToken); }
            catch (GoogleSignInRequiredException)
            {
                timing.Auth = AgyOutcome.AuthRequired;
                throw;
            }
        }
        string accessToken = tokens?.access_token ?? account.access_token;
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            timing.Auth = AgyOutcome.AuthRequired;
            throw new GoogleSignInRequiredException();
        }
        timing.Auth = tokens == null ? AgyOutcome.Skipped : AgyOutcome.Ok;
        // The Google token and CLI profile have independent authentication.
        // Drain both reads before validating or publishing any account changes.
        cancellationToken.ThrowIfCancellationRequested();
        var previousPlan = account.plan_type;
        var context = _googleApi.ReadQuotaContextAsync(accessToken, cancellationToken, timing);
        var google = _googleApi.FetchQuotaAsync(accessToken, cancellationToken, timing, context);
        async Task<bool> RequestCredits()
        {
            var info = await context.ConfigureAwait(false);
            return NeedsCliCredits(info.tier ?? previousPlan, info.credits);
        }
        // Profile discovery, signature verification and the shared login probe
        // all perform synchronous file I/O before the first asynchronous read.
        var cli = Task.Run(() => ReadWindowsUsageOnWorkerAsync(id, email, cancellationToken, batchLogin,
            timing: timing, requestCredits: RequestCredits), cancellationToken);
        await Task.WhenAll(google, cli).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var quota = await google;
        var (cliQuotas, needsRelink, cliCredits, linked) = await cli;
        // System models (chat_, tab_) are not usage quotas. Never let an API
        // response containing only those records replace a saved AI quota snapshot.
        var aiModels = quota.models.Values.Where(m =>
            !AntigravityQuotaRules.IsInternalModel(m.ModelId) &&
            !AntigravityQuotaRules.IsInternalModel(m.display_name)).ToList();

        var now = DateTimeOffset.UtcNow;

        bool cached;
        using (timing.Measure(AgyStage.Apply))
            cached = await MainThread.InvokeOnMainThreadAsync(Apply).ConfigureAwait(false);

#if WINDOWS
        if (cached) SessionLog.Record(SessionEvent.AgyQuotaCached);
#endif

        bool Apply()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (id != account.id || !string.Equals(email, account.email, StringComparison.OrdinalIgnoreCase))
                throw new OperationCanceledException("Account changed during refresh.", cancellationToken);
            if (linked.HasValue) account.AgyLinked = linked.Value;
            if (needsRelink.HasValue) account.AgyNeedsRelink = needsRelink.Value;
            var usedCache = AntigravityQuotaRules.ApplyQuotas(account, aiModels, cliQuotas, quota.PlanType, now);
            account.access_token = accessToken;
            if (!string.IsNullOrEmpty(tokens?.refresh_token))
                account.refresh_token = tokens.refresh_token;
            var balance = quota.Credits ?? cliCredits;
            account.CreditsStale = !balance.HasValue;
            if (balance is { } reportedCredits)
            {
                timing.Credits = AgyOutcome.Ok;
                account.CreditsReported = true;
                account.CreditsCheckedAt = DateTimeOffset.UtcNow;
                account.credits = reportedCredits;
            }
            if (!string.IsNullOrWhiteSpace(quota.PlanType))
                account.plan_type = quota.PlanType;
            account.last_updated = DateTime.Now;
            return usedCache;
        }
    }

    internal static async Task<(IReadOnlyList<ModelQuotaInfo> Quotas, bool? NeedsRelink, double? Credits, bool? Linked)> ReadWindowsUsageOnWorkerAsync(
        string id, string email, CancellationToken token, Lazy<Task<string?>>? batchLogin,
        AntigravityProfiles? profiles = null, AntigravityTiming? timing = null, Func<Task<bool>>? requestCredits = null)
    {
        bool hasPrivate;
        using (timing?.Measure(AgyStage.Profile))
        {
#if WINDOWS_PROJECTS
            profiles ??= AntigravityProfiles.Current;
#endif
            hasPrivate = profiles?.HasPrivateProfile(id) == true;
        }
        using var cli = timing?.Measure(AgyStage.Cli);
        // Once linked, only the verified private profile can supplement this
        // account. A failed CLI read must not replace its OAuth login.
        if (profiles != null && hasPrivate)
        {
            try
            {
                var usage = await profiles.ReadOnWorkerAsync(id, email, token, timing, requestCredits);
                token.ThrowIfCancellationRequested();
                return (usage.Quotas, false, usage.Credits, true);
            }
#if WINDOWS_PROJECTS
            catch (TerminalBusyException) when (!token.IsCancellationRequested)
            {
                // The terminal owns this profile. Use only the independent Google
                // response, preserving link status and the normal quota cache deadline.
                timing?.Cli = AgyOutcome.Skipped;
                return ([], null, null, null);
            }
#endif
            catch (AgyAuthenticationException) when (!token.IsCancellationRequested)
            {
                timing?.Cli = AgyOutcome.AuthRequired;
                return ([], true, null, profiles.IsLinked(id));
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is IOException or InvalidOperationException or FormatException or UnauthorizedAccessException or OperationCanceledException)
            {
                // A profile generation change invalidates even a successful CLI read.
                if (timing?.Cli is AgyOutcome.NotRun or AgyOutcome.Ok) timing.Cli = AgyOutcome.Failed;
                Log.Info("Private agy usage unavailable. Using the Google quota snapshot.");
                return ([], null, null, profiles.IsLinked(id));
            }
        }
        token.ThrowIfCancellationRequested();
        var shared = await AntigravityCliStatus.ReadUsageAsync(email, token, batchLogin?.Value, timing, requestCredits);
        return (shared.Quotas, null, shared.Credits, false);
    }
#endif
}
