using System.Collections.ObjectModel;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

public class AccountManagerService
{
    internal const string FileName = "accounts.json";
    private readonly string _filePath;
    internal bool LoadFailed { get; private set; }
    internal bool IsReadOnly { get; private set; }
    private void EnsureWritable()
    {
        if (IsReadOnly) throw new InvalidDataException("Account data could not be loaded.");
    }

    // Probe only unpublished rows. No probe can land on an account that has
    // since been reconnected, deleted or replaced with the same identifier.
    internal Func<string, bool>? ProbeAgyLink { get; init; }
#if MACCATALYST || WINDOWS_PROJECTS
        = AntigravityProfiles.Current.IsLinked;
#endif

    private Task LoadLinksAsync(List<CloudAccount> rows, int start = 0)
    {
        if (ProbeAgyLink is not { } probe || start >= rows.Count) return Task.CompletedTask;
        return Task.Run(() =>
        {
            for (int i = start; i < rows.Count; i++)
            {
                var row = rows[i];
                if (!row.HasCredentialConflict) row.AgyLinked = probe(row.id);
            }
        });
    }

    private readonly TokenStorageService _tokenStorage;
    private readonly SemaphoreSlim _saveSemaphore = new SemaphoreSlim(1, 1);
    public ObservableCollection<CloudAccount> Accounts { get; } = new();

    public AccountManagerService(TokenStorageService tokenStorage)
    {
        _filePath = AppDataPaths.GetDataFilePath(FileName, FileSystem.AppDataDirectory);
        _tokenStorage = tokenStorage;
    }

    /// <summary>
    /// Loads stored Google/Gemini accounts from file and migrates tokens to local token storage if necessary.
    /// </summary>
    public Task LoadAccountsAsync() => LoadAccountsAsync(AccountFileData.ReadStartupAsync());

    internal async Task LoadAccountsAsync(Task<AccountFileData.Startup> startup)
    {
        try
        {
            var files = await startup;
            var source = files.Google;
            var peer = files.Codex;
            LoadFailed = source.Incomplete;
            IsReadOnly = LoadFailed || peer.Incomplete;
            if (source.Json is not { } json) return;
            var list = AccountFileData.Google(json, out bool migrate, damaged: () => LoadFailed = true);
            IsReadOnly |= LoadFailed;
            foreach (var row in list)
            {
                if (!LoadFailed && peer.CanUseSharedKey(row.id)) continue;
                // An inline legacy credential must stay in its original file.
                if (row.HasGoogleLogin) IsReadOnly = true;
                row.access_token = "";
                row.refresh_token = null;
                row.HasCredentialConflict = row.HasError = true;
            }
            // Legacy accounts with no email are identified by their stored ID.
            var unique = list.DistinctBy(a => string.IsNullOrWhiteSpace(a.email)
                ? "id:" + a.id : "email:" + a.email, StringComparer.OrdinalIgnoreCase).ToList();
            var tokens = _tokenStorage.LoadAccountTokensAsync(unique.Where(a => !a.HasCredentialConflict).Select(a => a.id));
            await Task.WhenAll(tokens, LoadLinksAsync(unique));
            var storedTokens = await tokens;
            foreach (var acc in unique)
            {
                var (access, refresh, _) = storedTokens.GetValueOrDefault(acc.id);
                if (!string.IsNullOrEmpty(access)) acc.access_token = access;
                if (!string.IsNullOrEmpty(refresh)) acc.refresh_token = refresh;
            }
            Accounts.Clear();
            foreach (var acc in unique) Accounts.Add(acc);

            if (!IsReadOnly && (migrate || unique.Count != list.Count))
                await SaveAccountsAsync();
        }
        catch (Exception ex)
        {
            LoadFailed = IsReadOnly = true;
            Log.Error($"Failed to load accounts ({ex.GetType().Name})");
        }
    }

#if MACCATALYST
    // A new agy-only account has no app-managed Google tokens. Publish the card
    // only after its ID is durable, so a write failure can discard the new home.
    internal async Task AddCliAccountAsync(CloudAccount account)
    {
        EnsureWritable();
        await _saveSemaphore.WaitAsync();
        try
        {
            await JsonFileUtility.WriteAsync(_filePath, Accounts.Append(account).ToList());
            Accounts.Add(account);
        }
        finally { _saveSemaphore.Release(); }
    }
#endif

    // Google metadata is independent of the agy login. Never change the CLI identity,
    // reorder accounts or publish uncommitted credentials during a reconnect.
    internal async Task SaveMetadataLoginAsync(CloudAccount account, UserInfo info, TokenResponse tokens,
        bool sessionOnly = false)
    {
        EnsureWritable();
        await _saveSemaphore.WaitAsync();
        try
        {
            if (account.HasCredentialConflict || !Accounts.Contains(account) || string.IsNullOrWhiteSpace(info.email) ||
                !string.Equals(info.email, account.email, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(tokens.access_token))
                throw new InvalidDataException();

            var staged = JsonFileUtility.Deserialize<List<CloudAccount>>(
                JsonFileUtility.Serialize(new List<CloudAccount> { account }))!.Single();
            staged.name = string.IsNullOrWhiteSpace(info.name) ? account.name : info.name;
            staged.avatar_url = info.picture ?? "";
            var rows = Accounts.Select(a => a == account ? staged : a).ToList();
            var refresh = string.IsNullOrWhiteSpace(tokens.refresh_token) ? account.refresh_token : tokens.refresh_token;
            if (sessionOnly)
                await JsonFileUtility.WriteAsync(_filePath, rows);
            else
                refresh = await _tokenStorage.CommitLoginAsync(account.id, tokens.access_token, refresh,
                    () => JsonFileUtility.WriteAsync(_filePath, rows));
            account.GoogleSessionOnly = sessionOnly;
            account.access_token = tokens.access_token;
            account.refresh_token = refresh;
            account.name = staged.name;
            account.avatar_url = staged.avatar_url;
        }
        finally { _saveSemaphore.Release(); }
    }

    internal async Task SaveLoginAsync(CloudAccount account)
    {
        EnsureWritable();
        if (string.IsNullOrWhiteSpace(account.email)) throw new InvalidDataException();
        await _saveSemaphore.WaitAsync();
        try
        {
            var previous = Accounts.FirstOrDefault(a => string.Equals(a.email, account.email, StringComparison.OrdinalIgnoreCase));
            if (previous != null)
            {
                if (previous.HasCredentialConflict) throw new InvalidDataException();
                account.id = previous.id;
                account.HiddenModels = previous.HiddenModels;
                // Reconnecting updates credentials only. Keep the last successful
                // reading until the first post-login refresh actually completes.
                account.quotas = previous.quotas;
                CopyCredits(account, previous);
                account.last_updated = previous.last_updated;
                if (string.IsNullOrWhiteSpace(account.plan_type)) account.plan_type = previous.plan_type;
                if (string.IsNullOrWhiteSpace(account.refresh_token)) account.refresh_token = previous.refresh_token;
            }
            var rows = Accounts.Where(a => a != previous).Append(account).ToList();
            account.refresh_token = await _tokenStorage.CommitLoginAsync(account.id, account.access_token, account.refresh_token,
                () => JsonFileUtility.WriteAsync(_filePath, rows));
            AddOrUpdateAccount(account);
        }
        finally { _saveSemaphore.Release(); }
    }

    /// <summary>
    /// Saves all current Google/Gemini accounts to local storage and updates secure token storage.
    /// </summary>
    public async Task SaveAccountsAsync()
    {
        EnsureWritable();
        await _saveSemaphore.WaitAsync();
        try
        {
            // Ensure all tokens are in local token storage before saving JSON.
            await _tokenStorage.SaveAccountTokensAsync(Accounts.Where(account => !account.GoogleSessionOnly && !account.HasCredentialConflict).Select(account =>
                (account.id, (string?)account.access_token, account.refresh_token)).ToArray());

            await JsonFileUtility.WriteAsync(_filePath, Accounts.ToList());
        }
        finally
        {
            _saveSemaphore.Release();
        }
    }

    /// <summary>
    /// Adds a new Google/Gemini account or updates an existing one based on email matching.
    /// </summary>
    public void AddOrUpdateAccount(CloudAccount account)
    {
        if (string.IsNullOrEmpty(account.email)) return;
        var existing = Accounts.FirstOrDefault(a => string.Equals(a.email, account.email, StringComparison.OrdinalIgnoreCase));
        if (existing != null) Update(existing, account);
        else
        {
            if (string.IsNullOrEmpty(account.id)) account.id = Guid.NewGuid().ToString();
            Accounts.Add(account);
        }
        SortAccounts();
    }

    private static void Update(CloudAccount existing, CloudAccount account)
    {
        if (!string.IsNullOrEmpty(account.access_token)) existing.access_token = account.access_token;
        if (!string.IsNullOrEmpty(account.refresh_token)) existing.refresh_token = account.refresh_token;
        existing.name = account.name;
        existing.avatar_url = account.avatar_url;
        if (!string.IsNullOrWhiteSpace(account.plan_type))
            existing.plan_type = account.plan_type;
        CopyCredits(existing, account);
        CopyQuota(existing, account);
    }

    private static void CopyCredits(CloudAccount target, CloudAccount source)
    {
        target.CreditsReported = source.CreditsReported;
        target.CreditsCheckedAt = source.CreditsCheckedAt;
        target.CreditsStale = source.CreditsStale;
        target.credits = source.credits;
    }

    private static void CopyQuota(CloudAccount target, CloudAccount source)
    {
        target.quotas = source.quotas;
        target.last_updated = source.last_updated;
        target.HasError = source.HasError;
        target.LastErrorMessage = source.LastErrorMessage;
    }

    /// <summary>
    /// Sorts Google/Gemini accounts by their non-hidden model usage percentages in descending order.
    /// </summary>
    public void SortAccounts()
    {
        if (Accounts.Count <= 1)
            return;

        // Sort by total percentage of visible quotas (descending)
        var sorted = Accounts.OrderByDescending(GetTotalUsagePercentage).ToList();

        for (int i = 0; i < sorted.Count; i++)
        {
            var oldIndex = Accounts.IndexOf(sorted[i]);
            if (oldIndex != i)
            {
                Accounts.Move(oldIndex, i);
            }
        }
    }

    private double GetTotalUsagePercentage(CloudAccount acc)
    {
        if (acc.quotas == null || acc.quotas.Count == 0) return 0;

        var hidden = acc.HiddenModels?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>();
        
        // Only sum percentages for models that are NOT hidden
        return acc.quotas
            .Where(q => !hidden.Contains(q.display_name))
            .Sum(q => q.RemainingPercent);
    }

    /// <summary>
    /// Removes a specific Google/Gemini account from the saved list.
    /// </summary>
    internal async Task RemoveAccountEntryAsync(string accountId)
    {
        EnsureWritable();
        await _saveSemaphore.WaitAsync();
        try
        {
            var account = Accounts.Single(a => a.id == accountId);
            if (account.HasCredentialConflict) throw new InvalidDataException();
            await JsonFileUtility.WriteAsync(_filePath, Accounts.Where(a => a != account).ToList());
            Accounts.Remove(account);
        }
        finally { _saveSemaphore.Release(); }
    }

    /// <summary>
    /// Imports Google/Gemini accounts from a JSON file at the specified path.
    /// </summary>
    public async Task ImportAccountsAsync(string sourcePath, IEnumerable<string>? reservedIds = null)
    {
        EnsureWritable();
        var json = await AccountFileReader.ReadTextAsync(sourcePath);
        await _saveSemaphore.WaitAsync();
        try
        {
            var reserved = await AccountFileReader.ReservedAsync(codex: true, reservedIds);
            var rows = Accounts.ToList();
            foreach (var incoming in AccountFileData.Google(json, out _, rows, reserved))
            {
                if (string.IsNullOrWhiteSpace(incoming.email)) throw new InvalidDataException("Missing Google email.");
                int index = rows.FindIndex(a => string.Equals(a.email, incoming.email, StringComparison.OrdinalIgnoreCase));
                if (index < 0) { rows.Add(incoming); continue; }

                var existing = rows[index];
                if (existing.HasCredentialConflict) throw new InvalidDataException();
                incoming.id = existing.id;
                incoming.HiddenModels = existing.HiddenModels;
                if (existing.HasGoogleLogin)
                {
                    incoming.access_token = existing.access_token;
                    incoming.refresh_token = existing.refresh_token;
                }
                if (string.IsNullOrWhiteSpace(incoming.name)) incoming.name = existing.name;
                // A plan belongs to the quota reading. A newer credit timestamp
                // or a metadata-only backup cannot prove a change of plan.
                bool newerQuota = incoming.quotas.Count > 0 &&
                    Nullable.Compare(incoming.last_updated?.ToUniversalTime(), existing.last_updated?.ToUniversalTime()) > 0;
                if (string.IsNullOrWhiteSpace(incoming.plan_type) ||
                    (!newerQuota && !string.IsNullOrWhiteSpace(existing.plan_type)))
                    incoming.plan_type = existing.plan_type;
                if (incoming.quotas.Count == 0 || (!newerQuota && existing.quotas.Count > 0))
                    CopyQuota(incoming, existing);
                if (!incoming.HasCreditBalance || existing.HasCreditBalance &&
                    Nullable.Compare(incoming.CreditsCheckedAt, existing.CreditsCheckedAt) <= 0)
                    CopyCredits(incoming, existing);
                rows[index] = incoming;
            }
            await LoadLinksAsync(rows, Accounts.Count);
            await AccountFileData.CommitAsync(Accounts, rows, _filePath, _tokenStorage, Update);
            SortAccounts();
        }
        finally { _saveSemaphore.Release(); }
    }
}
