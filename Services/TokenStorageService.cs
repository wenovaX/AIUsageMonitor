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
    private readonly SemaphoreSlim _fileSemaphore = new(1, 1);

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
        await _fileSemaphore.WaitAsync();
        try
        {
            var tokens = await LoadStoreAsync();
            tokens[accountId] = new StoredTokenSet
            {
                AccessToken = LocalDataProtector.Protect(accessToken, ProtectionPurpose),
                RefreshToken = LocalDataProtector.Protect(refreshToken, ProtectionPurpose),
                ExpiresAt = expiresInSeconds.HasValue
                    ? DateTime.UtcNow.AddSeconds(expiresInSeconds.Value)
                    : null
            };

            await SaveStoreAsync(tokens);
            RemoveLegacySecureStorageTokens(accountId);
        }
        catch (Exception ex)
        {
            Log.Error("Failed to save tokens", ex);
        }
        finally
        {
            _fileSemaphore.Release();
        }
    }

    // Returns (access, refresh, expiresAt) – expiresAt may be null if not stored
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

        await _fileSemaphore.WaitAsync();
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
                        continue;
                    }

                    var legacy = await LoadLegacySecureStorageTokensAsync(id);
                    result[id] = legacy;
                    if (string.IsNullOrEmpty(legacy.AccessToken) && string.IsNullOrEmpty(legacy.RefreshToken) &&
                        !legacy.ExpiresAt.HasValue)
                        continue;
                    tokens[id] = new StoredTokenSet
                    {
                        AccessToken = LocalDataProtector.Protect(legacy.AccessToken, ProtectionPurpose),
                        RefreshToken = LocalDataProtector.Protect(legacy.RefreshToken, ProtectionPurpose),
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
                    RemoveLegacySecureStorageTokens(id);
            }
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
        await _fileSemaphore.WaitAsync();
        try
        {
            var tokens = await LoadStoreAsync();
            if (tokens.Remove(accountId))
            {
                await SaveStoreAsync(tokens);
            }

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

    internal async Task SaveAccountTokensAsync(
        IReadOnlyList<(string AccountId, string? AccessToken, string? RefreshToken)> accounts)
    {
        if (accounts.Count == 0)
            return;

        await _fileSemaphore.WaitAsync();
        try
        {
            var tokens = await LoadStoreAsync();
            var changed = new List<string>();
            foreach (var account in accounts)
            {
                tokens.TryGetValue(account.AccountId, out var stored);
                if (stored is not null && TokenMatches(stored.AccessToken, account.AccessToken) &&
                    TokenMatches(stored.RefreshToken, account.RefreshToken))
                    continue;

                tokens[account.AccountId] = new StoredTokenSet
                {
                    AccessToken = LocalDataProtector.Protect(account.AccessToken, ProtectionPurpose),
                    RefreshToken = LocalDataProtector.Protect(account.RefreshToken, ProtectionPurpose),
                    ExpiresAt = stored?.ExpiresAt
                };
                changed.Add(account.AccountId);
            }

            if (changed.Count == 0)
                return;
            await SaveStoreAsync(tokens);
            foreach (var accountId in changed)
                RemoveLegacySecureStorageTokens(accountId);
        }
        finally
        {
            _fileSemaphore.Release();
        }
    }

    private static bool TokenMatches(string stored, string? current)
    {
        if (string.IsNullOrEmpty(stored))
            return string.IsNullOrEmpty(current);
        if (!stored.StartsWith("enc1:", StringComparison.Ordinal))
            return false;
        try
        {
            return LocalDataProtector.Unprotect(stored, ProtectionPurpose) == current;
        }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException)
        {
            // Keep an unreadable record until a replacement credential is provided.
            return string.IsNullOrEmpty(current);
        }
    }

    private async Task SaveStoreAsync(Dictionary<string, StoredTokenSet> tokens)
    {
        await JsonFileUtility.WriteAsync(
            _filePath,
            tokens,
            new JsonSerializerOptions { WriteIndented = true });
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
