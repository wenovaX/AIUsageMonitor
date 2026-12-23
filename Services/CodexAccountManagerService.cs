using System.Collections.ObjectModel;
using System.Text.Json;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

public class CodexAccountManagerService
{
    private const string FileName = "codex_accounts.json";
    private readonly string _filePath;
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
    public async Task LoadAccountsAsync()
    {
        if (!File.Exists(_filePath)) return;
        try
        {
            var json = await JsonFileUtility.ReadTextAsync(_filePath);
            var list = JsonFileUtility.Deserialize<List<CodexAccount>>(json);
            if (list != null)
            {
                using var doc = JsonDocument.Parse(json);
                Accounts.Clear();
                bool needsRewrite = false;
                var storedTokens = await _tokenStorage.LoadAccountTokensAsync(
                    list.Where(account => !account.CliProfileId.HasValue).Select(account => account.id));
                foreach (var acc in list)
                {
                    var legacyTokens = LegacyAccountTokenReader.FindForAccount(doc.RootElement, acc.id);
                    var oldAccess = legacyTokens.AccessToken;
                    var oldRefresh = legacyTokens.RefreshToken;
                    needsRewrite |= !string.IsNullOrEmpty(oldAccess) || !string.IsNullOrEmpty(oldRefresh);
                    if (acc.CliProfileId is { } profileId)
                    {
                        acc.SubscriptionUntil = await CodexCliService.ReadSubscriptionUntilAsync(profileId, acc.email, acc.plan_type);
                        Accounts.Add(acc);
                        continue;
                    }

                    // Migration logic
                    var (storedAccess, storedRefresh, _) = storedTokens.GetValueOrDefault(acc.id);
                    
                    Log.Info($"Migration: Acc: {acc.email ?? acc.name} | JSON(acc:{!string.IsNullOrEmpty(oldAccess)}, ref:{!string.IsNullOrEmpty(oldRefresh)}) | Local(acc:{!string.IsNullOrEmpty(storedAccess)}, ref:{!string.IsNullOrEmpty(storedRefresh)})");

                    if (string.IsNullOrEmpty(storedAccess) && (!string.IsNullOrEmpty(oldAccess) || !string.IsNullOrEmpty(oldRefresh)))
                    {
                        Log.Info($"Migration: -> MIGRATING old tokens to local token storage for {acc.email ?? acc.name}");
                        acc.access_token = oldAccess ?? "";
                        acc.refresh_token = oldRefresh ?? "";
                    }
                    else
                    {
                        Log.Info($"Migration: -> KEEPING local tokens for {acc.email ?? acc.name}");
                        acc.access_token = storedAccess ?? "";
                        acc.refresh_token = storedRefresh ?? "";
                    }
                    Accounts.Add(acc);
                }

                if (needsRewrite)
                    await SaveAccountsAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Failed to load codex accounts", ex);
        }
    }

    /// <summary>
    /// Saves all current OpenAI/Codex accounts to local storage and updates secure token storage.
    /// </summary>
    public async Task SaveAccountsAsync()
    {
        await _saveSemaphore.WaitAsync();
        try
        {
            // Ensure all tokens are in local token storage before saving JSON.
            await _tokenStorage.SaveAccountTokensAsync(Accounts.Where(account => !account.CliProfileId.HasValue)
                .Select(account => (account.id, (string?)account.access_token, (string?)account.refresh_token)).ToArray());

            await JsonFileUtility.WriteAsync(_filePath, Accounts.ToList());
        }
        catch (Exception ex)
        {
            Log.Error("Failed to save codex accounts", ex);
        }
        finally
        {
            _saveSemaphore.Release();
        }
    }

    /// <summary>
    /// Adds a new OpenAI/Codex account or updates an existing one based on stable account identity.
    /// </summary>
    public void AddOrUpdateAccount(CodexAccount account)
    {
        var existing = FindMatchingAccount(account);
        if (existing != null)
        {
            if (existing.CliProfileId.HasValue)
                return;

            existing.access_token = account.access_token;
            if (!string.IsNullOrWhiteSpace(account.refresh_token))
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
            existing.secondaryWindowLabel = 
                string.IsNullOrWhiteSpace(account.secondaryWindowLabel) ? 
                string.Empty : $"{account.secondaryWindowLabel} ";
            if (!string.IsNullOrEmpty(account.login_method))
                existing.login_method = account.login_method;
            existing.HasError = account.HasError;
            existing.LastErrorMessage = account.LastErrorMessage;
            existing.IsTrialExpired = account.IsTrialExpired;
            existing.PrimaryResetAt = account.PrimaryResetAt;
            existing.SecondaryResetAt = account.SecondaryResetAt;
            existing.PrimaryWindowSeconds = account.PrimaryWindowSeconds;
            existing.SecondaryWindowSeconds = account.SecondaryWindowSeconds;
            existing.PromoMessage = account.PromoMessage;
            existing.last_updated = DateTime.Now;
            RemoveDuplicateAccounts(existing);
        }
        else
        {
            if (string.IsNullOrEmpty(account.id)) account.id = Guid.NewGuid().ToString();
            account.last_updated = DateTime.Now;
            Accounts.Add(account);
        }
        SortAccounts();
    }

    public CodexAccount? FindMatchingAccount(CodexAccount account) =>
        Accounts.FirstOrDefault(existing => IsSameAccount(existing, account));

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

        return
            (!string.IsNullOrWhiteSpace(existing.account_id) &&
             existing.account_id.Equals(incoming.account_id, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(existing.email) &&
             existing.email.Equals(incoming.email, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(existing.access_token) &&
             existing.access_token == incoming.access_token);
    }

    private void RemoveDuplicateAccounts(CodexAccount canonical)
    {
        var duplicates = Accounts
            .Where(account => !ReferenceEquals(account, canonical) && IsSameAccount(account, canonical))
            .ToList();

        foreach (var duplicate in duplicates)
        {
            Accounts.Remove(duplicate);
            _ = _tokenStorage.RemoveTokensAsync(duplicate.id);
        }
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
#if MACCATALYST
    internal async Task RemoveAccountEntryAsync(string accountId)
    {
        await _saveSemaphore.WaitAsync();
        try
        {
            var account = Accounts.Single(a => a.id == accountId);
            await JsonFileUtility.WriteAsync(_filePath, Accounts.Where(a => a != account).ToList());
            Accounts.Remove(account);
        }
        finally { _saveSemaphore.Release(); }
    }
#else
    public async Task RemoveAccountAsync(string accountId)
    {
        var acc = Accounts.FirstOrDefault(a => a.id == accountId);
        if (acc != null)
        {
            Accounts.Remove(acc);
            await _tokenStorage.RemoveTokensAsync(accountId);
            await SaveAccountsAsync();
        }
    }
#endif

    /// <summary>
    /// Imports OpenAI/Codex accounts from a JSON file at the specified path.
    /// </summary>
    public async Task ImportAccountsAsync(string sourcePath)
    {
        try
        {
            var json = await JsonFileUtility.ReadTextAsync(sourcePath);
            var list = JsonFileUtility.Deserialize<List<CodexAccount>>(json);
            if (list != null)
            {
                using var doc = JsonDocument.Parse(json);
                foreach (var acc in list)
                {
                    if (acc.CliProfileId.HasValue)
                    {
                        if (FindMatchingAccount(acc) is null)
                            AddOrUpdateAccount(acc);
                        continue;
                    }

                    var legacyTokens = LegacyAccountTokenReader.FindForAccount(doc.RootElement, acc.id);
                    if (!string.IsNullOrEmpty(legacyTokens.AccessToken))
                        acc.access_token = legacyTokens.AccessToken;
                    if (!string.IsNullOrEmpty(legacyTokens.RefreshToken))
                        acc.refresh_token = legacyTokens.RefreshToken;
                    AddOrUpdateAccount(acc);
                }
                await SaveAccountsAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Failed to import codex accounts", ex);
            throw;
        }
    }
}
