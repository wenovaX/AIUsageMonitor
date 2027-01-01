using System.Text;
using System.Text.Json;

namespace AIUsageMonitor.Services;

// The vault uses the exact spelling stored in each file. Normalize only for
// comparisons, including workspace keys retained after a switch to the CLI.
internal sealed class AccountIdentityIndex
{
    private readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);
    internal static string Key(string? value) =>
        Guid.TryParse(value, out var id) ? id.ToString("N") : value ?? "";

    internal bool Contains(string? value) => !string.IsNullOrWhiteSpace(value) && _keys.Contains(Key(value));

    internal void Reserve(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) _keys.Add(Key(value));
    }

    internal void Check(string id, string? workspace)
    {
        if (Contains(id) || Contains(workspace)) throw new InvalidDataException("Conflicting account identity.");
    }
}

// Read the IDs independently of the display model. An unusable row can still
// own a vault key. An unreadable file cannot prove that a key is unclaimed.
internal sealed class AccountFileSnapshot(string? json, AccountIdentityIndex owners, bool incomplete)
{
    internal string? Json { get; } = json;
    internal AccountIdentityIndex Owners { get; } = owners;
    internal bool Incomplete { get; } = incomplete;
    internal bool CanUseSharedKey(string id) => !Incomplete && !Owners.Contains(id);
}

internal static class AccountFileReader
{
    // Never manufacture a different credential ID by replacing undecodable bytes.
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    internal static Task<string> ReadTextAsync(string path) => File.ReadAllTextAsync(path, StrictUtf8);

    internal static async Task<AccountFileSnapshot> ReadAsync(bool codex)
    {
        var keys = new AccountIdentityIndex();
        try
        {
            var name = codex ? CodexAccountManagerService.FileName : AccountManagerService.FileName;
            var path = AppDataPaths.GetDataFilePath(name, FileSystem.AppDataDirectory);
            string json;
            try { json = await ReadTextAsync(path).ConfigureAwait(false); }
            catch (FileNotFoundException) { return new(null, keys, false); }

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return new(null, keys, true);
            bool incomplete = false;
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) { incomplete = true; continue; }
                // Old exports can omit the ID. A fresh ID is generated on import.
                if (row.TryGetProperty("id", out var id))
                {
                    var value = id.ValueKind == JsonValueKind.String ? id.GetString() : null;
                    if (string.IsNullOrWhiteSpace(value)) incomplete = true;
                    else keys.Reserve(value);
                }
                if (codex && row.TryGetProperty("account_id", out var workspace))
                {
                    if (workspace.ValueKind == JsonValueKind.String) keys.Reserve(workspace.GetString());
                    else if (workspace.ValueKind != JsonValueKind.Null) incomplete = true;
                }
            }
            return new(json, keys, incomplete);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or DecoderFallbackException or InvalidOperationException)
        {
            Log.Error($"Account file unavailable ({(codex ? "Codex" : "Antigravity")}, {ex.GetType().Name})");
            return new(null, keys, true);
        }
    }

    // Include the on-disk owners even if the other manager could not publish
    // every card, and pending changes that have not reached disk yet.
    internal static async Task<AccountIdentityIndex> ReservedAsync(bool codex, IEnumerable<string>? live)
    {
        var file = await ReadAsync(codex);
        if (file.Incomplete) throw new InvalidDataException("Account ownership unavailable.");
        foreach (var id in live ?? []) file.Owners.Reserve(id);
        return file.Owners;
    }
}
