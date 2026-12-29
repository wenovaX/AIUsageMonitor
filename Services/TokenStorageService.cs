using Microsoft.Maui.Storage;
using System.Text.Json;

namespace AIUsageMonitor.Services;

public class TokenStorageService
{
    private const string AccessTokenSuffix = "_access_token";
    private const string RefreshTokenSuffix = "_refresh_token";
    private const string FileName = "tokens.json";
    private const string ProtectionPurpose = "AIUsageMonitor.Tokens.v1";
    private readonly string _filePath = AppDataPaths.GetDataFilePath(FileName);
    // ForceYielding keeps vault operations off the UI thread even when the
    // semaphore is uncontended and the following file read completes inline.
    private readonly SemaphoreSlim _fileSemaphore = new(1, 1);
    private static readonly JsonSerializerOptions StoreOptions = new() { WriteIndented = true };

    // Accessed only under _fileSemaphore. Do not prolong the lifetime of a plaintext
    // credential. A changed disk record or a collected value requires verification.
    private readonly Dictionary<(string Id, bool Refresh), (string Stored, WeakReference<string> Value)> _verified = new();

    private void Remember(string id, StoredTokenSet stored, string? access, string? refresh)
    {
        RememberField(false, stored.AccessToken, access);
        RememberField(true, stored.RefreshToken, refresh);

        void RememberField(bool isRefresh, string cipher, string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || !cipher.StartsWith(ProtectedSecret.Prefix, StringComparison.Ordinal))
                return;
            if (_verified.TryGetValue((id, isRefresh), out var entry) && entry.Stored == cipher)
                entry.Value.SetTarget(value);
            else
                _verified[(id, isRefresh)] = (cipher, new(value));
        }
    }

    /// <summary>
    /// Saves the access and refresh tokens for a specific account without expiration information.
    /// </summary>
    public async Task SaveTokensAsync(string accountId, string? accessToken, string? refreshToken)
    {
        // Backward-compatible overload: stores tokens without expiration info.
        await SaveTokensAsync(accountId, accessToken, refreshToken, null);
    }

    // New overload that also stores the token expiration timestamp (UTC)
    /// <summary>
    /// Saves the access and refresh tokens along with an optional token expiration duration in seconds.
    /// </summary>
    public async Task SaveTokensAsync(string accountId, string? accessToken, string? refreshToken, int? expiresInSeconds)
    {
        await _fileSemaphore.WaitAsync().ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            var tokens = await LoadStoreAsync();
            tokens.TryGetValue(accountId, out var previous);
            tokens[accountId] = new StoredTokenSet
            {
                AccessToken = Merge(accountId, false, previous?.AccessToken, accessToken),
                RefreshToken = Merge(accountId, true, previous?.RefreshToken, refreshToken),
                ExpiresAt = expiresInSeconds.HasValue
                    ? DateTime.UtcNow.AddSeconds(expiresInSeconds.Value)
                    : null
            };

            await SaveStoreAsync(tokens);
            Remember(accountId, tokens[accountId], accessToken, refreshToken);
            TryRemoveMigratedTokens(accountId);
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to save tokens ({ex.GetType().Name})");
            throw;
        }
        finally
        {
            _fileSemaphore.Release();
        }
    }

    // Restore the previous encrypted record if the account list or ownership check fails.
    internal async Task<string> CommitLoginAsync(string id, string access, string? refresh, Func<Task> commit,
        int? expiresInSeconds = null)
    {
        await _fileSemaphore.WaitAsync();
        try
        {
            // Return to the caller's context for the account-list callback.
            var (store, old, effectiveRefresh) = await StageLoginAsync(id, access, refresh, expiresInSeconds);
            try { await commit(); }
            catch
            {
                if (old == null) store.Remove(id);
                else store[id] = old;
                await SaveStoreAsync(store);
                throw;
            }
            Remember(id, store[id], access, effectiveRefresh);
            return effectiveRefresh;
        }
        finally { _fileSemaphore.Release(); }
    }

    private async Task<(Dictionary<string, StoredTokenSet> Store, StoredTokenSet? Old, string Refresh)> StageLoginAsync(
        string id, string access, string? refresh, int? expiresInSeconds)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var store = await LoadStoreAsync();
        store.TryGetValue(id, out var old);
        // Reauthorization can omit the refresh token. Verify any retained value
        // before committing so a damaged record cannot invalidate both fields on restart.
        if (string.IsNullOrWhiteSpace(refresh) && old?.RefreshToken is { Length: > 0 } retained)
        {
            try { refresh = LocalDataProtector.Unprotect(retained, ProtectionPurpose); }
            catch (Exception ex) { throw new InvalidDataException("Stored refresh token is unreadable.", ex); }
            if (string.IsNullOrWhiteSpace(refresh))
                throw new InvalidDataException("Stored refresh token is empty.");
        }
        if (string.IsNullOrWhiteSpace(refresh)) refresh = "";
        store[id] = new StoredTokenSet
        {
            AccessToken = LocalDataProtector.Protect(access, ProtectionPurpose),
            RefreshToken = LocalDataProtector.Protect(refresh, ProtectionPurpose),
            ExpiresAt = expiresInSeconds.HasValue ? DateTime.UtcNow.AddSeconds(expiresInSeconds.Value) : null
        };
        await SaveStoreAsync(store);
        return (store, old, refresh);
    }

    /// <summary>
    /// Loads the access and refresh tokens, as well as the expiration time, for a specific account.
    /// </summary>
    public async Task<(string? AccessToken, string? RefreshToken, DateTime? ExpiresAt)> LoadTokensAsync(string accountId)
    {
        var result = await LoadAccountTokensAsync([accountId]);
        return result.GetValueOrDefault(accountId);
    }

    internal async Task<IReadOnlyDictionary<string, (string? AccessToken, string? RefreshToken, DateTime? ExpiresAt)>>
        LoadAccountTokensAsync(IEnumerable<string> accountIds)
    {
        var result = new Dictionary<string, (string? AccessToken, string? RefreshToken, DateTime? ExpiresAt)>();
        var ids = accountIds.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
            return result;

        await _fileSemaphore.WaitAsync().ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            var tokens = await LoadStoreAsync();
            var migrated = new List<string>();
            foreach (string id in ids)
            {
                try
                {
                    if (tokens.TryGetValue(id, out var stored))
                    {
                        result[id] = (
                            LocalDataProtector.Unprotect(stored.AccessToken, ProtectionPurpose),
                            LocalDataProtector.Unprotect(stored.RefreshToken, ProtectionPurpose),
                            stored.ExpiresAt);
                        if (NeedsUpgrade(stored.AccessToken) || NeedsUpgrade(stored.RefreshToken))
                        {
                            // Both fields must round-trip before replacing a legacy record.
                            var loaded = result[id];
                            var access = Upgrade(loaded.AccessToken);
                            var refresh = Upgrade(loaded.RefreshToken);
                            tokens[id] = new StoredTokenSet
                            {
                                AccessToken = access, RefreshToken = refresh, ExpiresAt = stored.ExpiresAt
                            };
                            migrated.Add(id);
                        }
                        continue;
                    }

                    var legacy = await LoadLegacySecureStorageTokensAsync(id);
                    result[id] = legacy;
                    if (string.IsNullOrEmpty(legacy.AccessToken) && string.IsNullOrEmpty(legacy.RefreshToken) &&
                        !legacy.ExpiresAt.HasValue)
                        continue;
                    tokens[id] = new StoredTokenSet
                    {
                        AccessToken = Upgrade(legacy.AccessToken),
                        RefreshToken = Upgrade(legacy.RefreshToken),
                        ExpiresAt = legacy.ExpiresAt
                    };
                    migrated.Add(id);
                }
                catch (Exception ex)
                {
                    Log.Error("Failed to read an account's token record", ex);
                }
            }
            if (migrated.Count > 0)
            {
                await SaveStoreAsync(tokens);
                foreach (string id in migrated)
                    TryRemoveMigratedTokens(id);
            }
            foreach (var (id, loaded) in result)
                if (tokens.TryGetValue(id, out var record))
                    Remember(id, record, loaded.AccessToken, loaded.RefreshToken);
        }
        catch (Exception ex)
        {
            Log.Error("Failed to load tokens", ex);
        }
        finally
        {
            _fileSemaphore.Release();
        }
        return result;
    }

    /// <summary>
    /// Removes all stored tokens for a specific account.
    /// </summary>
    public async Task RemoveTokensAsync(string accountId)
    {
        try { await RemoveTokensCheckedAsync(accountId); }
        catch (Exception ex) { Log.Error("Failed to remove tokens", ex); }
    }

    internal async Task RemoveTokensCheckedAsync(string accountId)
    {
        await _fileSemaphore.WaitAsync().ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            var tokens = await LoadStoreAsync();
            if (tokens.Remove(accountId))
            {
                await SaveStoreAsync(tokens);
            }

            _verified.Remove((accountId, false));
            _verified.Remove((accountId, true));
            RemoveLegacySecureStorageTokens(accountId);
        }
        finally
        {
            _fileSemaphore.Release();
        }
    }

    private async Task<Dictionary<string, StoredTokenSet>> LoadStoreAsync()
    {
        if (new FileInfo(_filePath).LinkTarget != null) throw new IOException();
        try
        {
            return await JsonFileUtility.ReadAsync<Dictionary<string, StoredTokenSet>>(_filePath)
                ?? throw new InvalidDataException();
        }
        catch (FileNotFoundException) { return new(); }
    }

    // Import may add credentials, never replace an existing login. Keep the
    // vault locked until the account file is durable or the addition rolled back.
    internal async Task CommitImportAsync(IReadOnlyList<(string Id, string? Access, string? Refresh)> additions,
        Func<Task> commit)
    {
        if (additions.Count == 0)
        {
            await commit();
            return;
        }
        await _fileSemaphore.WaitAsync();
        try
        {
            var previous = await StageImportAsync(additions);
            try { await commit(); }
            catch
            {
                if (previous != null) await SaveStoreAsync(previous);
                else File.Delete(_filePath);
                throw;
            }
        }
        finally { _fileSemaphore.Release(); }
    }

    private async Task<Dictionary<string, StoredTokenSet>?> StageImportAsync(
        IReadOnlyList<(string Id, string? Access, string? Refresh)> additions)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        bool existed = File.Exists(_filePath);
        var previous = await LoadStoreAsync();
        var staged = new Dictionary<string, StoredTokenSet>(previous);
        foreach (var (id, access, refresh) in additions)
        {
            if (previous.TryGetValue(id, out var stored) &&
                (!string.IsNullOrEmpty(stored.AccessToken) || !string.IsNullOrEmpty(stored.RefreshToken)))
                throw new InvalidDataException("Import would overwrite stored credentials.");
            staged[id] = new() { AccessToken = Upgrade(access), RefreshToken = Upgrade(refresh) };
        }
        await SaveStoreAsync(staged);
        return existed || previous.Count != 0 ? previous : null;
    }

    internal async Task SaveAccountTokensAsync(
        IReadOnlyList<(string AccountId, string? AccessToken, string? RefreshToken)> accounts)
    {
        if (accounts.Count == 0)
            return;

        await _fileSemaphore.WaitAsync().ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            var tokens = await LoadStoreAsync();
            Dictionary<string, (string? Access, string? Refresh)>? changed = null;
            foreach (var account in accounts)
            {
                tokens.TryGetValue(account.AccountId, out var stored);
                // A missing token on import, refresh or vault read failure is not a logout.
                if (string.IsNullOrEmpty(account.AccessToken) && string.IsNullOrEmpty(account.RefreshToken)) continue;
                var access = Merge(account.AccountId, false, stored?.AccessToken, account.AccessToken);
                var refresh = Merge(account.AccountId, true, stored?.RefreshToken, account.RefreshToken);
                if (access == stored?.AccessToken && refresh == stored?.RefreshToken) continue;
                tokens[account.AccountId] = new StoredTokenSet
                {
                    AccessToken = access,
                    RefreshToken = refresh,
                    ExpiresAt = stored?.ExpiresAt
                };
                changed ??= new(StringComparer.Ordinal);
                changed[account.AccountId] = (account.AccessToken, account.RefreshToken);
            }

            if (changed == null) return;
            await SaveStoreAsync(tokens);
            foreach (var (id, values) in changed)
            {
                Remember(id, tokens[id], values.Access, values.Refresh);
                TryRemoveMigratedTokens(id);
            }
        }
        finally
        {
            _fileSemaphore.Release();
        }
    }

    private static bool NeedsUpgrade(string value) =>
        !string.IsNullOrEmpty(value) && !value.StartsWith(ProtectedSecret.Prefix, StringComparison.Ordinal);

    private static string Upgrade(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var encrypted = LocalDataProtector.Protect(value, ProtectionPurpose);
        if (LocalDataProtector.Unprotect(encrypted, ProtectionPurpose) != value)
            throw new InvalidDataException("Credential migration verification failed.");
        return encrypted;
    }

    private string Merge(string id, bool refresh, string? stored, string? current)
    {
        if (string.IsNullOrWhiteSpace(current)) return stored ?? "";
        if (_verified.TryGetValue((id, refresh), out var entry) && entry.Stored == stored &&
            entry.Value.TryGetTarget(out var known) && known == current)
            return stored;
        if (!string.IsNullOrEmpty(stored) && LocalDataProtector.Unprotect(stored, ProtectionPurpose) == current)
            return stored;
        return LocalDataProtector.Protect(current, ProtectionPurpose);
    }

    private async Task SaveStoreAsync(Dictionary<string, StoredTokenSet> tokens)
    {
        await JsonFileUtility.WriteAsync(
            _filePath,
            tokens,
            StoreOptions);
    }

    private async Task<(string? AccessToken, string? RefreshToken, DateTime? ExpiresAt)> LoadLegacySecureStorageTokensAsync(string accountId)
    {
        if (OperatingSystem.IsMacCatalyst()) return default;
        var accessToken = await SecureStorage.Default.GetAsync($"{accountId}{AccessTokenSuffix}");
        var refreshToken = await SecureStorage.Default.GetAsync($"{accountId}{RefreshTokenSuffix}");
        var expiresStr = await SecureStorage.Default.GetAsync($"{accountId}_expires_at");
        DateTime? expiresAt = null;

        if (!string.IsNullOrEmpty(expiresStr) &&
            DateTime.TryParse(expiresStr, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
        {
            expiresAt = dt;
        }

        return (accessToken, refreshToken, expiresAt);
    }

    private static void TryRemoveMigratedTokens(string accountId)
    {
        try { RemoveLegacySecureStorageTokens(accountId); }
        catch (Exception ex) { Log.Error($"Legacy storage cleanup failed ({ex.GetType().Name})"); }
    }

    private static void RemoveLegacySecureStorageTokens(string accountId)
    {
        // The Mac port has no legacy Keychain entries or shared access group.
        if (OperatingSystem.IsMacCatalyst()) return;
        SecureStorage.Default.Remove($"{accountId}{AccessTokenSuffix}");
        SecureStorage.Default.Remove($"{accountId}{RefreshTokenSuffix}");
        SecureStorage.Default.Remove($"{accountId}_expires_at");
    }

    internal sealed class StoredTokenSet
    {
        public string AccessToken { get; set; } = "";
        public string RefreshToken { get; set; } = "";
        public DateTime? ExpiresAt { get; set; }
    }
}
