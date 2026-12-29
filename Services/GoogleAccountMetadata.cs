using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

// Google sign-in is optional on Mac. Keep the result separate until agy has verified
// the profile, so a failed or canceled quota read cannot update the wrong account.
internal readonly record struct GoogleAccountMetadata(string? Access, string? Refresh, string? Plan, double? Credits)
{
    internal static async Task<GoogleAccountMetadata> FetchAsync(
        GoogleApiService api, CloudAccount account, CancellationToken token, bool justAuthorized = false)
    {
        token.ThrowIfCancellationRequested();
        if (!account.HasGoogleLogin) return default;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        GoogleAccountMetadata result = default;
        try
        {
            var ct = deadline.Token;
            var tokens = justAuthorized || string.IsNullOrWhiteSpace(account.refresh_token)
                ? null : await api.RefreshTokenAsync(account.refresh_token, ct);
            var access = tokens?.access_token ?? account.access_token;
            if (string.IsNullOrWhiteSpace(access)) return default;
            result = new(access, tokens?.refresh_token, null, null);
            var context = await api.FetchProjectContextAsync(access, ct);
            result = result with { Plan = context.tier, Credits = context.credits };
            if (!result.Credits.HasValue)
                result = result with { Credits = await api.FetchCreditsAsync(access, ct) };
        }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            // A slow optional request must not discard an already verified plan.
            Log.Info("Antigravity metadata unavailable");
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    internal void ApplyTo(CloudAccount account)
    {
        if (!string.IsNullOrWhiteSpace(Access)) account.access_token = Access;
        if (!string.IsNullOrWhiteSpace(Refresh)) account.refresh_token = Refresh;
        if (!string.IsNullOrWhiteSpace(Plan)) account.plan_type = Plan;
        account.CreditsStale = !Credits.HasValue && account.HasCreditBalance;
        if (Credits is double balance)
        {
            account.CreditsReported = true;
            account.CreditsCheckedAt = DateTimeOffset.UtcNow;
            account.credits = balance;
        }
    }
}
