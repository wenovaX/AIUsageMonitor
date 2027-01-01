using AIUsageMonitor.Models;
using Request = AIUsageMonitor.Services.AccountOperations.Request;

namespace AIUsageMonitor.Services;

internal sealed partial class AccountActions
{
    internal bool GoogleSessionOnly => !MacKeychain.HasAccessGroup;

    internal Task<AccountResult?> ConnectMetadataAsync(Request request, CloudAccount account,
        Action<CloudAccount> linked) => request.RunAsync(async () =>
    {
        if (google.IsReadOnly) return new(ErrorKey: "account.recovery");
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
