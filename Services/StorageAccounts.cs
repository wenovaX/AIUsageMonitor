#if MAC_PERSONAL
using System.Text.Json;

namespace AIUsageMonitor.Services;

// Check the references used by the CLI adapters, without deserializing token values
// or requiring an online login. The whole tree (including unlinked accounts) moves.
internal static class StorageAccounts
{
    internal static void Validate(string root)
    {
        var data = Path.Combine(root, "data");
        if (Directory.EnumerateFiles(data, "cleanup-*.json").Any()) throw new InvalidDataException();
        foreach (var file in new[] { "notification_settings.json", "account_aliases.json", "tokens.json" })
        {
            var path = Path.Combine(data, file);
            if (!File.Exists(path)) continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        }

        var profiles = new HashSet<Guid>();
        foreach (var codex in new[] { true, false })
        {
            var store = Path.Combine(data, codex ? "codex_accounts.json" : "accounts.json");
            var homes = Path.Combine(data, codex ? "codex-profiles" : "agy-profiles");
            if (!File.Exists(store))
            {
                if (Directory.Exists(homes) && Directory.EnumerateDirectories(homes).Any())
                    throw new InvalidDataException();
                continue;
            }
            using var doc = JsonDocument.Parse(File.ReadAllText(store));
            var accounts = new HashSet<Guid>();
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                var id = row.GetProperty("id").GetGuid();
                if (id == Guid.Empty || !accounts.Add(id)) throw new InvalidDataException();
                if (codex)
                {
                    if (!row.TryGetProperty("CliProfileId", out var value) || value.ValueKind == JsonValueKind.Null) continue;
                    var profile = value.GetGuid();
                    var auth = new FileInfo(Path.Combine(homes, profile.ToString("N"), "auth.json"));
                    if (profile == Guid.Empty || !profiles.Add(profile) || !auth.Exists || auth.Length == 0 ||
                        auth.LinkTarget != null) throw new InvalidDataException();
                }
                else
                {
                    var home = Path.Combine(homes, id.ToString("N"));
                    var marker = new FileInfo(Path.Combine(home, "current"));
                    if (!marker.Exists) continue; // A Google-only account may not have agy.
                    if (marker.LinkTarget != null ||
                        !Guid.TryParseExact(File.ReadAllText(marker.FullName).Trim(), "N", out var key) ||
                        key == Guid.Empty || !Directory.Exists(Path.Combine(home, key.ToString("N"))))
                        throw new InvalidDataException();
                }
            }
        }
    }
}
#endif
