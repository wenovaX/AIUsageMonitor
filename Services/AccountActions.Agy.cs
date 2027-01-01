#if MACCATALYST || WINDOWS_PROJECTS
using AIUsageMonitor.Models;
using Request = AIUsageMonitor.Services.AccountOperations.Request;

namespace AIUsageMonitor.Services;

internal sealed partial class AccountActions
{
    internal AntigravityProfiles AgyProfiles { get; init; } = AntigravityProfiles.Current;
    internal bool AgyInstalled => AntigravityCliStatus.FindExecutable() != null;

    internal sealed class AgyAccountConflictException : InvalidOperationException;

    internal static Func<string, string?> CaptureAgyDestinations(IEnumerable<CloudAccount> accounts)
    {
        // EnrollAsync commits the home before returning. Keep conflicts in the
        // snapshot so they cannot be mistaken for a new account on the worker.
        var destinations = accounts.Select(a => (a.email, a.id, a.HasCredentialConflict)).ToArray();
        return email =>
        {
            var match = destinations.FirstOrDefault(a => string.Equals(a.email, email, StringComparison.OrdinalIgnoreCase));
            if (match.HasCredentialConflict) throw new AgyAccountConflictException();
            return match.id;
        };
    }

    internal Task<AccountResult?> ConnectAgyAsync(Request request, CloudAccount? account, bool anonymous,
        Action<CloudAccount> verified, bool onlyIfUnlinked = false) => request.RunAsync(async () =>
    {
        if (google.IsReadOnly) return new(ErrorKey: "account.recovery");
        var profiles = AgyProfiles;
        bool connected = false;
        try
        {
            await request.ExclusiveAsync(new(AiProvider.Antigravity, account?.id), account, async () =>
            {
#if WINDOWS_PROJECTS
                // Windows links the CLI only to a known Google account. Never replace
                // its OAuth credentials with credentials from the CLI.
                ArgumentNullException.ThrowIfNull(account);
#else
                if (account == null)
                {
                    // The provider-wide reservation keeps this lookup stable throughout enrollment.
                    var findAccount = CaptureAgyDestinations(google.Accounts);
                    var token = request.Token;
                    var identity = await Task.Run(() => profiles.EnrollAsync(findAccount, token), token);
                    account = google.Accounts.FirstOrDefault(a => a.id == identity.Id);
                    if (account == null)
                    {
                        account = new CloudAccount
                        {
                            id = identity.Id, email = identity.Email, name = identity.Email.Split('@')[0],
                            provider = "google", IsAnonymous = anonymous
                        };
                        // Enroll already committed the new home. Finish the matching
                        // account write even if cancellation arrives in between.
                        try { await google.AddCliAccountAsync(account); }
                        catch
                        {
                            if (!google.Accounts.Contains(account)) await Task.Run(() => profiles.Remove(identity.Id));
                            throw;
                        }
                    }
                }
                else
#endif
                {
                    var (id, email, token) = (account.id, account.email, request.Token);
                    await Task.Run(() => profiles.ConnectAsync(id, email, token, onlyIfUnlinked), token);
                    if (id != account.id || email != account.email) throw new InvalidDataException();
                }

                connected = true;
                request.Check(AiProvider.Antigravity, account);
                account.AgyLinked = true;
                verified(account);
#if MACCATALYST
                var (usageId, usageEmail) = (account.id, account.email);
                var usage = await profiles.ReadAsync(usageId, usageEmail, request.Token);
                request.Check(AiProvider.Antigravity, account);
                if (account.id != usageId || account.email != usageEmail) throw new InvalidDataException();
                account.UpdateQuotas(AntigravityQuotaRules.UsableWindows(usage).Where(AntigravityCliStatus.IsWindowQuota));
                account.last_updated = DateTime.Now;
                account.HasError = false;
                account.LastErrorMessage = "";
                await google.SaveAccountsAsync();
                await profiles.RecordStageAsync(account.id, "usage-verified");
#endif
            });
            return new(account);
        }
        catch (AgyAccountConflictException) { return new(ErrorKey: "account.recovery"); }
#if MAC_PERSONAL || WINDOWS_PROJECTS
        catch (TerminalBusyException) { throw; }
#endif
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested)
        {
            if (account != null) await profiles.RecordStageAsync(account.id, connected ? "refresh-canceled" : "login-canceled");
            throw;
        }
        catch (Exception ex)
        {
            string key = connected ? "errors.agy_usage_pending" : ex switch
            {
                InvalidDataException => "errors.agy_mismatch",
                UnauthorizedAccessException => "errors.agy_not_saved",
                OperationCanceledException => "errors.agy_timeout",
                IOException => "errors.agy_storage",
                _ => "errors.agy_failed"
            };
            if (account != null) await profiles.RecordStageAsync(account.id, key);
            Log.Error($"agy connection: {key} ({ex.GetType().Name})");
            return new(connected ? account : null, key);
        }
    }, "errors.agy_failed");
}
#endif
