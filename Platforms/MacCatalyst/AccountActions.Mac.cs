using AIUsageMonitor.Models;
using Request = AIUsageMonitor.Services.AccountOperations.Request;

namespace AIUsageMonitor.Services;

internal sealed partial class AccountActions
{
    internal bool GoogleSessionOnly => !MacKeychain.HasAccessGroup;
    internal bool AgyInstalled => AntigravityCliStatus.FindExecutable() != null;

    internal Task<AccountResult?> ConnectAgyAsync(Request request, CloudAccount? account, bool anonymous,
        Action<CloudAccount> verified) => request.RunAsync(async () =>
    {
        var profiles = AntigravityProfiles.Current;
        bool connected = false;
        try
        {
            await request.ExclusiveAsync(new(AiProvider.Antigravity, account?.id), account, async () =>
            {
                if (account == null)
                {
                    var identity = await profiles.EnrollAsync(email => google.Accounts.FirstOrDefault(a =>
                        string.Equals(a.email, email, StringComparison.OrdinalIgnoreCase))?.id, request.Token);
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
                            if (!google.Accounts.Contains(account)) profiles.Remove(identity.Id);
                            throw;
                        }
                    }
                }
                else await profiles.ConnectAsync(account.id, account.email, request.Token);

                connected = true;
                request.Check(AiProvider.Antigravity, account);
                verified(account);
                var usage = await profiles.ReadAsync(account.id, account.email, request.Token);
                request.Check(AiProvider.Antigravity, account);
                account.UpdateQuotas(usage.Where(AntigravityCliStatus.IsWindowQuota));
                account.last_updated = DateTime.Now;
                account.HasError = false;
                account.LastErrorMessage = "";
                await google.SaveAccountsAsync();
                profiles.RecordStage(account.id, "usage-verified");
            });
            return new(account);
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested)
        {
            if (account != null) profiles.RecordStage(account.id, connected ? "refresh-canceled" : "login-canceled");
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
            if (account != null) profiles.RecordStage(account.id, key);
            Log.Error($"agy connection: {key} ({ex.GetType().Name})");
            return new(connected ? account : null, key);
        }
    }, "errors.agy_failed");

    internal Task<AccountResult?> ConnectMetadataAsync(Request request, CloudAccount account,
        Action<CloudAccount> linked) => request.RunAsync(async () =>
    {
        request.Check(AiProvider.Antigravity, account);
        var login = await radar.AuthorizeAsync(request.Token);
        var info = await radar.GetUserInfoAsync(login.access_token, request.Token);
        request.Check(AiProvider.Antigravity, account);
        if (!string.Equals(info.email, account.email, StringComparison.OrdinalIgnoreCase))
            return new(ErrorKey: "errors.agy_mismatch");

        await request.ExclusiveAsync(new(AiProvider.Antigravity, account.id), account, async () =>
        {
            await google.SaveMetadataLoginAsync(account, info, login, GoogleSessionOnly);
            linked(account);
            await radar.UpdateMetadataAsync(account, request.Token);
            await google.SaveAccountsAsync();
        });
        return new(account);
    }, "errors.agy_metadata");
}
