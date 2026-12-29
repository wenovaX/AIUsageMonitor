using System.Collections.ObjectModel;
using System.Diagnostics;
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

    public async Task UpdateAccountDataAsync(CloudAccount account, CancellationToken cancellationToken = default, Task<string?>? batchLogin = null)
    {
#if MACCATALYST
        // The Google account supplies plan and credits only. Quota windows come from agy.
        // The CLI and Google use independent credentials. Overlap their I/O,
        // then commit both results on the UI thread after identity validation.
        var quotas = ReadCliQuotasAsync(account, cancellationToken, batchLogin);
        var metadata = GoogleAccountMetadata.FetchAsync(_googleApi, account, cancellationToken);
        await Task.WhenAll(quotas, metadata);
        cancellationToken.ThrowIfCancellationRequested();
        var usage = await quotas;
        bool hasUsage = usage.Any(q => q.ModelId == "agy-gemini" && AntigravityCliStatus.IsWindowQuota(q));
        if (!hasUsage && account.quotas.Any(q => q.ModelId == "agy-gemini"))
            throw new InvalidOperationException(Localization.LocalizationManager.Text("errors.agy_refresh"));

        (await metadata).ApplyTo(account);
        if (hasUsage)
        {
            account.UpdateQuotas(usage.Where(AntigravityCliStatus.IsWindowQuota));
            account.last_updated = DateTime.Now;
        }
#else
        var stopwatch = Stopwatch.StartNew();
        var tokens = string.IsNullOrEmpty(account.refresh_token)
            ? null : await _googleApi.RefreshTokenAsync(account.refresh_token, cancellationToken);
        string accessToken = tokens?.access_token ?? account.access_token;
        if (string.IsNullOrEmpty(accessToken))
            throw new InvalidOperationException("Antigravity sign-in is required.");
        var credits = await _googleApi.FetchCreditsAsync(accessToken, cancellationToken);
        var quota = await _googleApi.FetchQuotaAsync(accessToken, cancellationToken);

        var cliQuotas = await ReadCliQuotasAsync(account, cancellationToken, batchLogin);
        // System models (chat_, tab_) are not usage quotas. Never let an API
        // response containing only those records replace a saved AI quota snapshot.
        var aiModels = quota.models.Values.Where(m =>
            !AntigravityQuotaRules.IsInternalModel(m.ModelId) &&
            !AntigravityQuotaRules.IsInternalModel(m.display_name)).ToList();

        if (aiModels.Count == 0 && !cliQuotas.Any(q => !q.Disabled))
            throw new Exception("No usable AI quota data received; quota snapshot was not replaced.");

        var now = DateTimeOffset.UtcNow;
        bool hasAnyValidAiData = aiModels.Any(m => m.RemainingPercent > 0 ||
            (m.ResetAt is { } reset && reset > now));
        
        // If there are AI models, but ALL of them are 0% and have stale "0h 0m" reset times, it's a backend glitch.
        if (cliQuotas.Count == 0 && aiModels.Count > 0 && !hasAnyValidAiData && account.quotas.Count > 0)
        {
            Log.Error($"Invalid quota data: {aiModels.Count} models");
            
            throw new Exception("Received suspiciously invalid or zeroed quota data (ignored).");
        }

        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            account.access_token = accessToken;
            if (!string.IsNullOrEmpty(tokens?.refresh_token))
                account.refresh_token = tokens.refresh_token;
            account.CreditsStale = !credits.HasValue;
            if (credits is { } reportedCredits)
            {
                account.CreditsReported = true;
                account.CreditsCheckedAt = DateTimeOffset.UtcNow;
                account.credits = reportedCredits;
            }
            if (!string.IsNullOrWhiteSpace(quota.PlanType))
                account.plan_type = quota.PlanType;
            ApplyQuotas(account, aiModels, cliQuotas);
            account.last_updated = DateTime.Now;
        });

        stopwatch.Stop();
        Log.Info($"Antigravity refresh completed: models={quota.models.Count}, elapsedMs={stopwatch.ElapsedMilliseconds}");
#endif
    }

#if MACCATALYST
    internal async Task UpdateMetadataAsync(CloudAccount account, CancellationToken token)
    {
        var result = await GoogleAccountMetadata.FetchAsync(_googleApi, account, token, justAuthorized: true);
        token.ThrowIfCancellationRequested();
        result.ApplyTo(account);
    }
#endif

    private static async Task<IReadOnlyList<ModelQuotaInfo>> ReadCliQuotasAsync(
        CloudAccount account, CancellationToken token, Task<string?>? batchLogin)
    {
#if MACCATALYST
        if (AntigravityProfiles.Current.IsLinked(account.id))
        {
            try { return await AntigravityProfiles.Current.ReadAsync(account.id, account.email, token); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or FormatException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(Localization.LocalizationManager.Text("errors.agy_refresh"), ex);
            }
        }
#endif
        return await AntigravityCliStatus.ReadUsageAsync(account.email, token, batchLogin);
    }

    internal static void ApplyQuotas(CloudAccount account, List<ModelQuotaInfo> aiModels,
        IReadOnlyList<ModelQuotaInfo> cliQuotas)
    {
        var windows = AntigravityQuotaRules.UsableWindows(cliQuotas);
        var merged = aiModels.Where(api => !windows.Any(cli =>
            cli.WindowDurationSeconds == api.WindowDurationSeconds &&
            AntigravityQuotaRules.IsGemini(cli.ModelId, cli.display_name) ==
            AntigravityQuotaRules.IsGemini(api.ModelId, api.display_name))).ToList();
        foreach (var cli in windows)
        {
            var matching = aiModels.Where(api => api.WindowDurationSeconds == cli.WindowDurationSeconds &&
                AntigravityQuotaRules.IsGemini(api.ModelId, api.display_name) ==
                AntigravityQuotaRules.IsGemini(cli.ModelId, cli.display_name)).ToArray();
            if (matching.Length > 0 && matching.All(q => q.RequiresCredits == true)) cli.RequiresCredits = true;
            else if (matching.Length > 0 && matching.All(q => q.RequiresCredits == false)) cli.RequiresCredits = false;
            merged.Add(cli);
        }
        if (merged.Count == 0) throw new InvalidOperationException("No usable quota data.");
        account.UpdateQuotas(merged);
    }
}
