using System.Collections.ObjectModel;
using System.Text.Json;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

public class AccountManagerService
{
    private const string FileName = "accounts.json";
    private readonly string _filePath;
    private bool _readFailed;
    private void EnsureWritable()
    {
        if (_readFailed) throw new InvalidDataException("Account data could not be loaded.");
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
    public async Task LoadAccountsAsync()
    {
        if (!File.Exists(_filePath)) return;

        try
        {
            var json = await JsonFileUtility.ReadTextAsync(_filePath);
            var list = JsonFileUtility.Deserialize<List<CloudAccount>>(json);
            if (list == null) throw new InvalidDataException();
            using var doc = JsonDocument.Parse(json);
            Accounts.Clear();
            // Deduplicate by email just in case the file is corrupted
            var uniqueList = list.GroupBy(a => a.email, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First()).ToArray();
            bool needsRewrite = uniqueList.Length != list.Count;
            var storedTokens = await _tokenStorage.LoadAccountTokensAsync(uniqueList.Select(account => account.id));
            foreach (var acc in uniqueList)
            {
                var legacyTokens = LegacyAccountTokenReader.FindForAccount(doc.RootElement, acc.id);
                var oldAccess = legacyTokens.AccessToken;
                var oldRefresh = legacyTokens.RefreshToken;
                needsRewrite |= !string.IsNullOrEmpty(oldAccess) || !string.IsNullOrEmpty(oldRefresh);

                var (storedAccess, storedRefresh, _) = storedTokens.GetValueOrDefault(acc.id);
                acc.access_token = string.IsNullOrEmpty(storedAccess) ? oldAccess ?? "" : storedAccess;
                acc.refresh_token = string.IsNullOrEmpty(storedRefresh) ? oldRefresh ?? "" : storedRefresh;
                Accounts.Add(acc);
            }

            if (needsRewrite)
                await SaveAccountsAsync();
        }
        catch (Exception ex)
        {
            _readFailed = true;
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
            if (!Accounts.Contains(account) || string.IsNullOrWhiteSpace(info.email) ||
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
                account.id = previous.id;
                account.HiddenModels = previous.HiddenModels;
                // Reconnecting updates credentials only. Keep the last successful
                // reading until the first post-login refresh actually completes.
                account.quotas = previous.quotas;
                account.credits = previous.credits;
                account.CreditsReported = previous.CreditsReported;
                account.CreditsCheckedAt = previous.CreditsCheckedAt;
                account.CreditsStale = previous.CreditsStale;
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
            await _tokenStorage.SaveAccountTokensAsync(Accounts.Where(account => !account.GoogleSessionOnly).Select(account =>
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
        if (existing != null)
        {
            if (!string.IsNullOrEmpty(account.access_token)) existing.access_token = account.access_token;
            if (!string.IsNullOrEmpty(account.refresh_token)) existing.refresh_token = account.refresh_token;
            existing.name = account.name;
            existing.avatar_url = account.avatar_url;
            if (!string.IsNullOrWhiteSpace(account.plan_type))
                existing.plan_type = account.plan_type;
            existing.credits = account.credits;
            existing.CreditsCheckedAt = account.CreditsCheckedAt;
            existing.CreditsStale = account.CreditsStale;
            existing.CreditsReported = account.CreditsReported;
            existing.quotas = account.quotas;
            existing.last_updated = account.last_updated;
            existing.HasError = account.HasError;
            existing.LastErrorMessage = account.LastErrorMessage;
        }
        else
        {
            if (string.IsNullOrEmpty(account.id)) account.id = Guid.NewGuid().ToString();
            Accounts.Add(account);
        }
        SortAccounts();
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
            await JsonFileUtility.WriteAsync(_filePath, Accounts.Where(a => a != account).ToList());
            Accounts.Remove(account);
        }
        finally { _saveSemaphore.Release(); }
    }

    /// <summary>
    /// Imports Google/Gemini accounts from a JSON file at the specified path.
    /// </summary>
    public async Task ImportAccountsAsync(string sourcePath)
    {
        try
        {
            var json = await JsonFileUtility.ReadTextAsync(sourcePath);
            var list = JsonFileUtility.Deserialize<List<CloudAccount>>(json);
            if (list == null) throw new InvalidDataException();
            using var doc = JsonDocument.Parse(json);
            foreach (var acc in list)
            {
                var legacyTokens = LegacyAccountTokenReader.FindForAccount(doc.RootElement, acc.id);
                if (!string.IsNullOrEmpty(legacyTokens.AccessToken))
                    acc.access_token = legacyTokens.AccessToken;
                if (!string.IsNullOrEmpty(legacyTokens.RefreshToken))
                    acc.refresh_token = legacyTokens.RefreshToken;
                AddOrUpdateAccount(acc);
            }
            await SaveAccountsAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to import accounts: {ex.Message}");
            throw;
        }
    }
}
