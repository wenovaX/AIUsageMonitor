namespace AIUsageMonitor.Services;

internal sealed class AccountFileService(
    AccountManagerService antigravity,
    CodexAccountManagerService codex)
{
    internal string Export(AiProvider provider) => provider switch
    {
        AiProvider.Antigravity => JsonFileUtility.Serialize(antigravity.Accounts.ToList()),
        AiProvider.Codex => JsonFileUtility.Serialize(codex.Accounts.ToList()),
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Account export is unsupported.")
    };

    internal async Task ImportAsync(AiProvider provider, string path)
    {
        switch (provider)
        {
            case AiProvider.Antigravity:
                await antigravity.ImportAccountsAsync(path);
                break;
            case AiProvider.Codex:
                await codex.ImportAccountsAsync(path);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(provider), provider, "Account import is unsupported.");
        }
    }
}
