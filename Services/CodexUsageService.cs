using System.Net;
using AIUsageMonitor.Models;
using static AIUsageMonitor.Services.CodexApiService;

namespace AIUsageMonitor.Services;

internal sealed class CodexUsageService(CodexCliService cli, CodexApiService api,
    OpenAIAuthService auth, TokenStorageService tokens, CodexAccountManagerService accounts)
{
    // RefreshCoordinator runs on the UI thread. Resume on its context before
    // publishing the result to the observable account or touching the collection.
    internal async Task RefreshAsync(CodexAccount account, CancellationToken token, bool reuseServer)
    {
        var profile = account.CliProfileId;
        var email = account.email;
        EnsureCurrent(account, profile, email, token);
        if (OperatingSystem.IsMacCatalyst() && profile is null)
            throw new CodexCliAuthenticationException("errors.codex_cli_signed_out");

        var usage = profile is { } id
            ? await cli.ReadUsageAsync(id, email, token, reuseServer)
            : await api.FetchUsageAsync(account.access_token,
                string.IsNullOrEmpty(account.account_id) ? null : account.account_id, token);

        EnsureCurrent(account, profile, email, token);
        if (usage is not null) ApplyUsage(account, usage);
    }

    private void EnsureCurrent(CodexAccount account, Guid? profile, string email, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (profile != account.CliProfileId || !string.Equals(account.email, email, StringComparison.OrdinalIgnoreCase)
            || !accounts.Accounts.Contains(account))
            throw new OperationCanceledException("Codex account changed during refresh.", token);
    }

    internal static void ApplyUsage(CodexAccount account, CodexUsageResponse usage)
    {
        var primary = usage.RateLimit?.PrimaryWindow;
        var secondary = usage.RateLimit?.SecondaryWindow;
        if (primary is null && secondary is null && usage.Credits is null)
            throw new InvalidDataException("Received suspiciously invalid usage data (all elements are null).");

        // Some accounts only have the longer window. Always display the shorter one first.
        if (primary is null || (secondary is { LimitWindowSeconds: > 0 } &&
            primary.LimitWindowSeconds > secondary.LimitWindowSeconds))
            (primary, secondary) = (secondary, primary);

        // Validate and format before publishing any changes to a previously valid reading.
        string firstLabel = FormatWindowName(primary?.LimitWindowSeconds ?? 0);
        string secondLabel = secondary is null ? string.Empty : FormatWindowName(secondary.LimitWindowSeconds);
        string firstReset = primary is null ? string.Empty : FormatResetTime(primary.ResetAt);
        string secondReset = secondary is null ? string.Empty : FormatResetTime(secondary.ResetAt);
        var balance = usage.Credits?.GetBalance();
        var promo = usage.Promo?.Message ?? string.Empty;
        bool expired = promo.Contains("To continue using Codex", StringComparison.OrdinalIgnoreCase) ||
            promo.Contains("start a free trial of Plus", StringComparison.OrdinalIgnoreCase);

        account.SubscriptionUntil = usage.SubscriptionUntil;
        if (!string.IsNullOrEmpty(usage.PlanType)) account.plan_type = usage.PlanType;
        if (!string.IsNullOrWhiteSpace(usage.AccountId)) account.account_id = usage.AccountId;
        account.PrimaryWindowSeconds = primary?.LimitWindowSeconds;
        account.SecondaryWindowSeconds = secondary?.LimitWindowSeconds;
        account.PrimaryResetAt = primary?.ResetAt ?? 0;
        account.SecondaryResetAt = secondary?.ResetAt ?? 0;
        account.primaryUsedPercent = expired ? 100 : primary?.UsedPercent ?? 0;
        account.secondaryUsedPercent = secondary?.UsedPercent ?? 0;
        account.primaryWindowLabel = firstLabel;
        account.secondaryWindowLabel = secondLabel;
        account.primaryResetDescription = firstReset;
        account.secondaryResetDescription = secondReset;
        account.CreditsStale = balance is null;
        if (usage.Credits is { } credits)
        {
            account.has_credits = credits.HasCredits;
            account.unlimited_credits = credits.Unlimited;
            if (balance is { } value)
            {
                account.credits = value;
                account.CreditsCheckedAt = DateTimeOffset.UtcNow;
            }
        }
        account.PromoMessage = promo;
        account.IsTrialExpired = expired;
        account.last_updated = DateTime.Now;
    }

    internal static bool IsLegacyAuthError(Exception error) =>
        error is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden };

    internal async Task<bool> RecoverAsync(CodexAccount account, Exception error, CancellationToken token)
    {
        if (account.CliProfileId.HasValue || !IsLegacyAuthError(error)) return false;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var email = account.email;
        var id = account.id;
        var legacyId = account.account_id;
        EnsureCurrent(account, null, email, deadline.Token);
        var (_, refreshToken, _) = await tokens.LoadTokensAsync(id);
        if (string.IsNullOrEmpty(refreshToken) && !string.IsNullOrEmpty(legacyId) && legacyId != id)
            (_, refreshToken, _) = await tokens.LoadTokensAsync(legacyId);
        if (string.IsNullOrEmpty(refreshToken)) return false;

        EnsureCurrent(account, null, email, deadline.Token);
        var refreshed = await auth.RefreshTokenAsync(refreshToken, deadline.Token);
        EnsureCurrent(account, null, email, deadline.Token);
        account.access_token = refreshed.access_token;
        account.refresh_token = string.IsNullOrEmpty(refreshed.refresh_token) ? refreshToken : refreshed.refresh_token;
        await tokens.SaveTokensAsync(id, account.access_token, account.refresh_token, refreshed.expires_in);
        return true;
    }
}
