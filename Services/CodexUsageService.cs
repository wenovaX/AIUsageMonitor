using System.Net;
using AIUsageMonitor.Models;
using static AIUsageMonitor.Services.CodexApiService;

namespace AIUsageMonitor.Services;

internal sealed class CodexUsageService(CodexCliService cli, CodexApiService api,
    OpenAIAuthService auth, TokenStorageService tokens, CodexAccountManagerService accounts,
    AccountManagerService google)
{
    // RefreshCoordinator runs on the UI thread. Resume on its context before
    // publishing the result to the observable account or touching the collection.
    internal async Task RefreshAsync(CodexAccount account, CancellationToken token, bool reuseServer)
    {
        var profile = account.CliProfileId;
        var email = account.email;
        var workspace = account.account_id;
#if WINDOWS_PROJECTS
        var binding = account.CliWorkspace;
#endif
        EnsureCurrent(account, profile, email, token);
        if (OperatingSystem.IsMacCatalyst() && profile is null)
            throw new CodexCliAuthenticationException("errors.codex_cli_signed_out");

        var usage = profile is { } id
            ? await Task.Run(() =>
            {
#if WINDOWS_PROJECTS
                if (TerminalSessions.IsBusy(id))
                {
                    if (binding is { } bound && (bound.Profile != id || bound.VaultKey != workspace))
                        throw new TerminalBusyException();
                    return CodexCliService.ReadActiveUsageAsync(api, id, email, binding?.Id ?? workspace, token);
                }
#elif MAC_PERSONAL
                TerminalProtection.RequireIdle(id);
#endif
                return cli.ReadUsageAsync(id, email, token, reuseServer);
            }, token)
            : await api.FetchUsageAsync(account.access_token,
                string.IsNullOrEmpty(workspace) ? null : workspace, token);

        EnsureCurrent(account, profile, email, token);
#if WINDOWS_PROJECTS
        if (account.CliWorkspace != binding) throw new OperationCanceledException(token);
#endif
        if (account.account_id != workspace) throw new OperationCanceledException(token);
        if (usage is not null) ApplyUsage(account, usage);
    }

    private void EnsureCurrent(CodexAccount account, Guid? profile, string email, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (account.HasCredentialConflict)
            throw new InvalidOperationException("Login ownership conflict.");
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

    // Old builds used workspace IDs in the same vault as per-row logins. A
    // workspace can have several members, including rows now linked to the CLI.
    private bool IsExclusiveKey(CodexAccount account, string key)
    {
        if (string.IsNullOrWhiteSpace(key) || accounts.IsReadOnly || google.IsReadOnly) return false;
        var canonical = AccountIdentityIndex.Key(key);
        bool Matches(string? value) =>
            string.Equals(canonical, AccountIdentityIndex.Key(value), StringComparison.OrdinalIgnoreCase);
        return !accounts.Accounts.Any(other => other != account && (Matches(other.id) || Matches(other.account_id)))
            && !google.Accounts.Any(other => Matches(other.id));
    }

    internal async Task<bool> RecoverAsync(CodexAccount account, Exception error, CancellationToken token)
    {
        if (OperatingSystem.IsMacCatalyst() || account.HasCredentialConflict ||
            account.CliProfileId.HasValue || !IsLegacyAuthError(error)) return false;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var email = account.email;
        var id = account.id;
        var legacyId = account.account_id;
        var originalAccess = account.access_token;
        var originalRefresh = account.refresh_token;
        bool fallback = false;

        bool CanRecover()
        {
            EnsureCurrent(account, null, email, deadline.Token);
            return account.id == id && account.account_id == legacyId &&
                account.access_token == originalAccess && account.refresh_token == originalRefresh &&
                IsExclusiveKey(account, id) && (!fallback || IsExclusiveKey(account, legacyId));
        }

        if (!CanRecover()) return false;
        // A missing credential has an empty entry. An unreadable one is omitted
        // from the result and must never be replaced by a workspace credential.
        var loaded = await tokens.LoadAccountTokensAsync([id]);
        if (!loaded.TryGetValue(id, out var source)) return false;
        if (string.IsNullOrEmpty(source.RefreshToken))
        {
            fallback = true;
            // A former member's workspace entry may survive deletion. Current
            // membership alone cannot establish who originally saved it.
            if (legacyId == id || !CanRecover() || string.IsNullOrWhiteSpace(originalAccess) ||
                source.AccessToken != originalAccess) return false;
            source = await tokens.LoadTokensAsync(legacyId);
            if (source.AccessToken != originalAccess) return false;
        }
        var refreshToken = source.RefreshToken;
        if (string.IsNullOrWhiteSpace(refreshToken)) return false;

        bool StillOwned() => CanRecover() && !accounts.Accounts.Any(other =>
            other != account && (other.refresh_token == refreshToken ||
                !string.IsNullOrWhiteSpace(source.AccessToken) && other.access_token == source.AccessToken));
        if (!StillOwned()) return false;
        var refreshed = await auth.RefreshTokenAsync(refreshToken, deadline.Token);
        if (!StillOwned() || string.IsNullOrWhiteSpace(refreshed.access_token)) return false;
        var nextRefresh = string.IsNullOrWhiteSpace(refreshed.refresh_token) ? refreshToken : refreshed.refresh_token;
        await tokens.CommitLoginAsync(id, refreshed.access_token, nextRefresh, () =>
        {
            // Still under the vault lock. Throwing restores the previous record.
            if (!StillOwned()) throw new OperationCanceledException("Codex account changed during recovery.", deadline.Token);
            account.access_token = refreshed.access_token;
            account.refresh_token = nextRefresh;
            return Task.CompletedTask;
        }, refreshed.expires_in);
        return true;
    }
}
