using System.Collections.ObjectModel;
using System.Diagnostics;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

public class GoogleRadarService
{
    private readonly GoogleApiService _googleApi;
    private readonly OAuthService _oauthService = new();

    public GoogleRadarService()
    {
        _googleApi = new GoogleApiService();
    }

    public string RedirectUri => _oauthService.RedirectUri;

    public string GetAuthUrl()
    {
        var state = _oauthService.CreateState();
        return _googleApi.GetAuthUrl(RedirectUri, state);
    }

    public async Task<string> ReceiveCodeAsync(string authUrl, CancellationToken cancellationToken = default) => await _oauthService.ReceiveCodeAsync(authUrl, cancellationToken);

    public async Task<TokenResponse> ExchangeCodeAsync(string code) => await _googleApi.ExchangeCodeAsync(code, RedirectUri);

    public async Task<UserInfo> GetUserInfoAsync(string accessToken) => await _googleApi.GetUserInfoAsync(accessToken);

    public async Task UpdateAccountDataAsync(CloudAccount account, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var tokens = string.IsNullOrEmpty(account.refresh_token)
            ? null : await _googleApi.RefreshTokenAsync(account.refresh_token, cancellationToken);
        string accessToken = tokens?.access_token ?? account.access_token;
        if (string.IsNullOrEmpty(accessToken))
            throw new InvalidOperationException("Antigravity sign-in is required.");
        var credits = await _googleApi.FetchCreditsAsync(accessToken, cancellationToken);
        var quota = await _googleApi.FetchQuotaAsync(accessToken, cancellationToken);

        if (quota == null || quota.models.Count == 0)
        {
            throw new Exception("Failed to fetch quota or received empty data.");
        }

        // Global validation check: Ensure the response isn't completely zeroed out unexpectedly (Stale Cache Bug)
        // System models (chat_, tab_) often bypass quotas, so we must check if the actual AI models are valid.
        var aiModels = quota.models.Values.Where(m => !m.display_name.StartsWith("chat_", StringComparison.OrdinalIgnoreCase) && 
                                                      !m.display_name.StartsWith("tab_", StringComparison.OrdinalIgnoreCase)).ToList();
        
        bool hasAnyValidAiData = aiModels.Any(m => m.percentage > 0 || (!string.IsNullOrWhiteSpace(m.resetTime) && m.resetTime != "0h 0m"));
        
        // If there are AI models, but ALL of them are 0% and have stale "0h 0m" reset times, it's a backend glitch.
        if (aiModels.Count > 0 && !hasAnyValidAiData && account.quotas.Count > 0)
        {
            var dumpErr = string.Join(", ", quota.models.Values.Select(m => $"{m.display_name}:{m.percentage}%|{m.resetTime}"));
            Log.Error($"InvalidData: {account.email} -> {dumpErr}");
            
            throw new Exception("Received suspiciously invalid or zeroed quota data (ignored).");
        }

        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            account.access_token = accessToken;
            if (!string.IsNullOrEmpty(tokens?.refresh_token))
                account.refresh_token = tokens.refresh_token;
            account.credits = credits;
            if (!string.IsNullOrWhiteSpace(quota.PlanType))
                account.plan_type = quota.PlanType;
            account.UpdateQuotas(quota.models.Values);
            account.last_updated = DateTime.Now;
        });

        stopwatch.Stop();
        Log.Info($"Antigravity refresh completed: models={quota.models.Count}, elapsedMs={stopwatch.ElapsedMilliseconds}");
    }
}
