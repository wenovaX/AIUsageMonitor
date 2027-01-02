using System.Collections.ObjectModel;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

public class CodexAccountManagerService
{
    internal const string FileName = "codex_accounts.json";
    private readonly string _filePath;
    internal bool LoadFailed { get; private set; }
    internal bool IsReadOnly { get; private set; }
    private void EnsureWritable()
    {
        if (IsReadOnly) throw new InvalidDataException("Account data could not be loaded.");
    }

    private readonly TokenStorageService _tokenStorage;
    private readonly SemaphoreSlim _saveSemaphore = new SemaphoreSlim(1, 1);
    public ObservableCollection<CodexAccount> Accounts { get; } = new();

    public CodexAccountManagerService(TokenStorageService tokenStorage)
    {
        _filePath = AppDataPaths.GetDataFilePath(FileName, FileSystem.AppDataDirectory);
        _tokenStorage = tokenStorage;
    }

    /// <summary>
    /// Loads stored OpenAI/Codex accounts from file and migrates tokens to local token storage if necessary.
    /// </summary>
    public Task LoadAccountsAsync() => LoadAccountsAsync(AccountFileData.ReadStartupAsync());

    internal async Task LoadAccountsAsync(Task<AccountFileData.Startup> startup)
    {
        try
        {
            var files = await startup;
            var source = files.Codex;
            var peer = files.Google;
            LoadFailed = source.Incomplete;
            IsReadOnly = LoadFailed || peer.Incomplete;
            if (source.Json is not { } json) return;
            var list = AccountFileData.Codex(json, out bool migrate, damaged: () => LoadFailed = true);
            IsReadOnly |= LoadFailed;
            foreach (var row in list)
            {
                // Private CLI credentials never come from the shared vault.
                if (!LoadFailed && (row.CliProfileId.HasValue || peer.CanUseSharedKey(row.id))) continue;
                if (row.access_token.Length != 0 || row.refresh_token.Length != 0) IsReadOnly = true;
                row.access_token = row.refresh_token = "";
                row.HasCredentialConflict = row.HasError = true;
            }
            var storedTokens = await _tokenStorage.LoadAccountTokensAsync(
                list.Where(account => !account.CliProfileId.HasValue && !account.HasCredentialConflict).Select(account => account.id));
            foreach (var acc in list)
            {
                if (acc.HasCredentialConflict) continue;
                if (acc.CliProfileId is { } profileId)
                {
#if WINDOWS_PROJECTS
                    var metadata = await CodexCliService.ReadProfileMetadataAsync(profileId, acc.email, acc.plan_type);
                    if (metadata.Workspace != null) acc.CliWorkspace = (profileId, acc.account_id, metadata.Workspace);
                    acc.SubscriptionUntil = metadata.Until;
#else
                    acc.SubscriptionUntil = await CodexCliService.ReadSubscriptionUntilAsync(profileId, acc.email, acc.plan_type);
#endif
                    continue;
                }
                var (access, refresh, _) = storedTokens.GetValueOrDefault(acc.id);
                if (!string.IsNullOrEmpty(access)) acc.access_token = access;
                if (!string.IsNullOrEmpty(refresh)) acc.refresh_token = refresh;
            }
            Accounts.Clear();
            foreach (var acc in list) Accounts.Add(acc);

            if (migrate && !IsReadOnly)
                await SaveAccountsAsync();
        }
        catch (Exception ex)
        {
            LoadFailed = IsReadOnly = true;
            Log.Error($"Failed to load codex accounts ({ex.GetType().Name})");
        }
    }

    internal async Task SaveCliLoginAsync(CodexAccount account, Guid profile, string plan,
        CancellationToken token = default, Action? verifyCommit = null)
    {
        EnsureWritable();
        if (account.HasCredentialConflict) throw new InvalidDataException();
        await _saveSemaphore.WaitAsync(token);
        try
        {
#if MAC_PERSONAL || WINDOWS_PROJECTS
            var expected = account.CliProfileId;
            await TerminalProtection.RequireIdleAsync(expected);
            token.ThrowIfCancellationRequested();
            if (expected != account.CliProfileId) throw new InvalidOperationException("Codex profile changed.");
#endif
            // Do not attach an uncommitted CLI profile to a live account.
            var staged = JsonFileUtility.Deserialize<List<CodexAccount>>(
                JsonFileUtility.Serialize(new List<CodexAccount> { account }))!.Single();
            // Publish the new login's optional display date only after persistence.
#if WINDOWS_PROJECTS
            var (workspace, until) = await CodexCliService.ReadProfileMetadataAsync(profile, account.email, plan, token);
#else
            var until = await CodexCliService.ReadSubscriptionUntilAsync(profile, account.email, plan, token);
#endif
            void Attach(CodexAccount row)
            {
                row.CliProfileId = profile;
#if WINDOWS_PROJECTS
                row.CliWorkspace = workspace == null ? null : (profile, row.account_id, workspace);
#endif
                row.login_method = "cli";
                row.SubscriptionUntil = until;
                row.plan_type = plan;
                row.access_token = row.refresh_token = string.Empty;
            }
            Attach(staged);
            var rows = Accounts.ToList();
            int index = rows.IndexOf(account);
            if (index < 0) rows.Add(staged);
            else rows[index] = staged;
            await JsonFileUtility.WriteAsync(_filePath, rows,
                verify: verifyCommit == null ? null : (_, _) => verifyCommit(), cancellationToken: token);
            Attach(account);
            if (!Accounts.Contains(account)) Accounts.Add(account);
        }
        finally { _saveSemaphore.Release(); }
    }

    /// <summary>
    /// Saves all current OpenAI/Codex accounts to local storage and updates secure token storage.
    /// </summary>
    public async Task SaveAccountsAsync()
    {
        EnsureWritable();
        await _saveSemaphore.WaitAsync();
        try
        {
            // Ensure all tokens are in local token storage before saving JSON.
            await _tokenStorage.SaveAccountTokensAsync(Accounts.Where(account => !account.CliProfileId.HasValue && !account.HasCredentialConflict)
                .Select(account => (account.id, (string?)account.access_token, (string?)account.refresh_token)).ToArray());

            await JsonFileUtility.WriteAsync(_filePath, Accounts.ToList());
        }
        finally
        {
            _saveSemaphore.Release();
        }
    }

    private static void Update(CodexAccount existing, CodexAccount account)
    {
        existing.access_token = account.access_token;
        existing.refresh_token = account.refresh_token;
        existing.name = account.name;
        existing.email = account.email;
        existing.account_id = account.account_id;
        existing.plan_type = account.plan_type;
        existing.credits = account.credits;
        existing.CreditsCheckedAt = account.CreditsCheckedAt;
        existing.CreditsStale = account.CreditsStale;
        existing.has_credits = account.has_credits;
        existing.unlimited_credits = account.unlimited_credits;
        existing.primaryUsedPercent = account.primaryUsedPercent;
        existing.primaryWindowLabel = account.primaryWindowLabel;
        existing.primaryResetDescription = account.primaryResetDescription;
        existing.secondaryUsedPercent = account.secondaryUsedPercent;
        existing.secondaryWindowLabel = account.secondaryWindowLabel;
        existing.secondaryResetDescription = account.secondaryResetDescription;
        existing.login_method = account.login_method;
        existing.HasError = account.HasError;
        existing.LastErrorMessage = account.LastErrorMessage;
        existing.IsTrialExpired = account.IsTrialExpired;
        existing.PrimaryResetAt = account.PrimaryResetAt;
        existing.SecondaryResetAt = account.SecondaryResetAt;
        existing.PrimaryWindowSeconds = account.PrimaryWindowSeconds;
        existing.SecondaryWindowSeconds = account.SecondaryWindowSeconds;
        existing.PromoMessage = account.PromoMessage;
        existing.last_updated = account.last_updated;
    }

    private static bool IsSameAccount(CodexAccount existing, CodexAccount incoming)
    {
        if (!string.IsNullOrWhiteSpace(existing.id) &&
            existing.id.Equals(incoming.id, StringComparison.OrdinalIgnoreCase))
            return true;

        if (existing.CliProfileId.HasValue && incoming.CliProfileId.HasValue)
            return existing.CliProfileId == incoming.CliProfileId ||
                (!string.IsNullOrWhiteSpace(existing.email) &&
                 string.Equals(existing.email, incoming.email, StringComparison.OrdinalIgnoreCase));

        if (existing.CliProfileId.HasValue || incoming.CliProfileId.HasValue)
            return false;

        // A workspace can be shared by different people, and one person can
        // have more than one workspace. Neither alone proves a conflicting match.
        if (!string.IsNullOrWhiteSpace(existing.email) && !string.IsNullOrWhiteSpace(incoming.email) &&
            !string.Equals(existing.email, incoming.email, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(existing.account_id) && !string.IsNullOrWhiteSpace(incoming.account_id))
            return string.Equals(existing.account_id, incoming.account_id, StringComparison.OrdinalIgnoreCase);
        return
            (!string.IsNullOrWhiteSpace(existing.email) &&
             existing.email.Equals(incoming.email, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(existing.access_token) &&
             existing.access_token == incoming.access_token);
    }


    /// <summary>
    /// Sorts OpenAI/Codex accounts by plan priority, usage percentage, and reset time.
    /// </summary>
    public void SortAccounts()
    {
        if (Accounts.Count <= 1)
            return;

        // 1. Get a sorted list
        var sorted = Accounts.OrderBy(a => GetTierPriority(a.plan_type))
                            .ThenByDescending(a => a.primaryUsedPercent)
                            .ThenBy(a => GetResetTimestamp(a))
                            .ToList();

        // 2. Synchronize ObservableCollection without clearing (to maintain scroll position if possible)
        for (int i = 0; i < sorted.Count; i++)
        {
            var oldIndex = Accounts.IndexOf(sorted[i]);
            if (oldIndex != i)
            {
                Accounts.Move(oldIndex, i);
            }
        }
    }

    private static int GetTierPriority(string? planType)
    {
        var tier = ProviderPlans.Classify(AiProvider.Codex, planType);
        return ProviderPlans.IsPaid(tier) ? 1 : tier == ProviderPlanTier.Free ? 2 : 3;
    }

    private long GetResetTimestamp(CodexAccount acc)
    {
        // Use the stored timestamp. If it's 0 (no limit or not loaded), use a very far future date.
        if (acc.PrimaryResetAt <= 0) return DateTimeOffset.MaxValue.ToUnixTimeSeconds();
        return acc.PrimaryResetAt;
    }

    /// <summary>
    /// Removes a specific OpenAI/Codex account from the saved list.
    /// </summary>
    internal async Task RemoveAccountEntryAsync(string accountId)
    {
        EnsureWritable();
        await _saveSemaphore.WaitAsync();
        try
        {
            var account = Accounts.Single(a => a.id == accountId);
            if (account.HasCredentialConflict) throw new InvalidDataException();
#if MAC_PERSONAL || WINDOWS_PROJECTS
            var expected = account.CliProfileId;
            await TerminalProtection.RequireIdleAsync(expected);
            if (expected != account.CliProfileId) throw new InvalidOperationException("Codex profile changed.");
#endif
            await JsonFileUtility.WriteAsync(_filePath, Accounts.Where(a => a != account).ToList());
            Accounts.Remove(account);
        }
        finally { _saveSemaphore.Release(); }
    }

    /// <summary>
    /// Imports OpenAI/Codex accounts from a JSON file at the specified path.
    /// </summary>
    public async Task ImportAccountsAsync(string sourcePath, IEnumerable<string>? reservedIds = null)
    {
        EnsureWritable();
        var json = await AccountFileReader.ReadTextAsync(sourcePath);
        await _saveSemaphore.WaitAsync();
        try
        {
            var reserved = await AccountFileReader.ReservedAsync(codex: false, reservedIds);
            var rows = Accounts.ToList();
            foreach (var incoming in AccountFileData.Codex(json, out _, rows, reserved))
            {
                int index = rows.FindIndex(a => IsSameAccount(a, incoming));
                if (index < 0) { rows.Add(incoming); continue; }

                var existing = rows[index];
                if (existing.HasCredentialConflict) throw new InvalidDataException();
                // Only an explicit CLI login may attach or replace a local home.
                if (existing.CliProfileId.HasValue || incoming.CliProfileId.HasValue) continue;
                incoming.id = existing.id;
                if (existing.access_token.Length > 0 || existing.refresh_token.Length > 0)
                {
                    incoming.access_token = existing.access_token;
                    incoming.refresh_token = existing.refresh_token;
                }
                if (string.IsNullOrWhiteSpace(incoming.name)) incoming.name = existing.name;
                if (string.IsNullOrWhiteSpace(incoming.email)) incoming.email = existing.email;
                if (string.IsNullOrWhiteSpace(incoming.account_id)) incoming.account_id = existing.account_id;
                if (string.IsNullOrWhiteSpace(incoming.login_method)) incoming.login_method = existing.login_method;
                rows[index] = incoming;
            }
            await AccountFileData.CommitAsync(Accounts, rows, _filePath, _tokenStorage, Update);
            SortAccounts();
        }
        finally { _saveSemaphore.Release(); }
    }
}
