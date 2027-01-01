using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

// Validate a whole backup before looking up tokens or publishing any rows.
internal static class AccountFileData
{
    internal static List<CloudAccount> Google(string json, out bool migrate, IEnumerable<CloudAccount>? current = null,
        AccountIdentityIndex? reserved = null, Action? damaged = null) =>
        Read(json, out migrate, current, reserved, damaged, (element, tokens) =>
    {
        CloudAccount row;
        try { row = Deserialize<CloudAccount>(element); }
        catch (JsonException) when (element.TryGetProperty("quotas", out _))
        {
            // A damaged reading is disposable. Identity and login fields still
            // have to deserialize successfully before we can use the account.
            var metadata = JsonNode.Parse(element.GetRawText())!.AsObject();
            metadata.Remove("quotas", out var quotas);
            row = JsonFileUtility.Deserialize<CloudAccount>(metadata.ToJsonString())!;
            if (quotas is JsonArray items)
                foreach (var item in items.OfType<JsonObject>())
                {
                    try { row.quotas.Add(JsonFileUtility.Deserialize<ModelQuotaInfo>(item.ToJsonString())!); }
                    catch (JsonException) { /* Preserve other valid windows. */ }
                }
        }
        if (row.quotas.Any(q => q is null)) row.quotas = new(row.quotas.Where(q => q is not null));
        // Exports include zero explicitly. A flag alone cannot confirm a balance.
        if (row.CreditsReported == true && !element.TryGetProperty("credits", out _))
        {
            row.CreditsReported = null;
            row.CreditsCheckedAt = null;
            row.CreditsStale = true;
        }
        row.access_token = tokens.AccessToken ?? "";
        row.refresh_token = tokens.RefreshToken;
        return row;
    });

    internal static List<CodexAccount> Codex(string json, out bool migrate, IEnumerable<CodexAccount>? current = null,
        AccountIdentityIndex? reserved = null, Action? damaged = null) =>
        Read(json, out migrate, current, reserved, damaged, (element, tokens) =>
    {
        var row = Deserialize<CodexAccount>(element);
        row.name ??= "";
        row.email ??= "";
        row.login_method ??= "manual";
        if (!row.CliProfileId.HasValue)
        {
            row.access_token = tokens.AccessToken ?? "";
            row.refresh_token = tokens.RefreshToken ?? "";
        }
        return row;
    });

    private static T Deserialize<T>(JsonElement row) where T : class =>
        JsonFileUtility.Deserialize<T>(row.GetRawText()) ?? throw new InvalidDataException();

    internal sealed record Startup(AccountFileSnapshot Google, AccountFileSnapshot Codex);

    internal static async Task<Startup> ReadStartupAsync()
    {
        var files = await Task.WhenAll(AccountFileReader.ReadAsync(codex: false),
            AccountFileReader.ReadAsync(codex: true)).ConfigureAwait(false);
        return new(files[0], files[1]);
    }

    private static List<T> Read<T>(string json, out bool migrate, IEnumerable<T>? current, AccountIdentityIndex? reserved, Action? damaged,
        Func<JsonElement, LegacyAccountTokens, T> parse) where T : class, IRefreshableAccount
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException();
        var owners = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in current ?? [])
            if (!owners.TryAdd(AccountIdentityIndex.Key(existing.id), existing))
                throw new InvalidDataException("Conflicting account identity.");
        var seen = new Dictionary<string, LegacyAccountTokens>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<T>();
        migrate = false;
        foreach (var element in document.RootElement.EnumerateArray())
        {
            // Only a cold start may display the intact rows of a damaged file.
            // Backups and ambiguous ownership are always rejected as a unit.
            T row;
            LegacyAccountTokens tokens;
            try
            {
                if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
                tokens = LegacyAccountTokenReader.Read(element);
                row = parse(element, tokens);
                if (string.IsNullOrWhiteSpace(row.id)) throw new InvalidDataException();
            }
            catch (Exception ex) when (damaged != null && ex is JsonException or InvalidDataException)
            {
                damaged();
                continue;
            }
            var key = AccountIdentityIndex.Key(row.id);
            reserved?.Check(row.id, (row as CodexAccount)?.account_id);
            if (owners.TryGetValue(key, out var owner) && Conflicts(owner, row))
                throw new InvalidDataException("Conflicting account identity.");
            migrate |= tokens != default || !element.TryGetProperty("id", out _);
            if (!seen.TryAdd(key, tokens))
            {
                // At startup two spellings may have distinct saved logins. Do not
                // discard either vault key by migrating the first row arbitrarily.
                if ((current == null && owners[key].id != row.id) || tokens != seen[key] ||
                    row is CodexAccount duplicate && owners[key] is CodexAccount previous &&
                    previous.CliProfileId != duplicate.CliProfileId)
                    throw new InvalidDataException("Conflicting account credentials.");
                migrate = true;
                continue;
            }
            if (owner != null)
            {
                if (row is CloudAccount google) google.id = owner.id;
                else if (row is CodexAccount cx) cx.id = owner.id;
            }
            owners[key] = row;
            rows.Add(row);
        }
        return rows;
    }

    private static bool Conflicts(IRefreshableAccount owner, IRefreshableAccount row) => (owner, row) switch
    {
        (CloudAccount a, CloudAccount b) => !string.Equals(a.email, b.email, StringComparison.OrdinalIgnoreCase),
        (CodexAccount a, CodexAccount b) => Different(a.email, b.email) ||
            Different(a.account_id, b.account_id) ||
            (a.CliProfileId.HasValue && b.CliProfileId.HasValue && a.CliProfileId != b.CliProfileId),
        _ => true
    };

    private static bool Different(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) &&
        !string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static LegacyAccountTokens Credentials(IRefreshableAccount? row) => row switch
    {
        CloudAccount { HasGoogleLogin: true } google => new(google.access_token, google.refresh_token),
        CodexAccount { CliProfileId: null } codex when codex.access_token.Length > 0 || codex.refresh_token.Length > 0
            => new(codex.access_token, codex.refresh_token),
        _ => default
    };

    // Rows keep their positions until both files commit. Preserve observable
    // object identity for any existing cards, detail panel and CLI operations.
    internal static async Task CommitAsync<T>(ObservableCollection<T> live, List<T> staged, string file,
        TokenStorageService vault, Action<T, T> update) where T : class, IRefreshableAccount
    {
        var additions = new List<(string Id, string? Access, string? Refresh)>();
        for (int i = 0; i < staged.Count; i++)
        {
            var original = i < live.Count ? live[i] : null;
            if (ReferenceEquals(staged[i], original) || Credentials(original) != default) continue;
            var tokens = Credentials(staged[i]);
            if (tokens != default) additions.Add((staged[i].id, tokens.AccessToken, tokens.RefreshToken));
        }
        await vault.CommitImportAsync(additions, () => JsonFileUtility.WriteAsync(file, staged));
        for (int i = 0; i < staged.Count; i++)
            if (i == live.Count) live.Add(staged[i]);
            else if (!ReferenceEquals(live[i], staged[i])) update(live[i], staged[i]);
    }
}
