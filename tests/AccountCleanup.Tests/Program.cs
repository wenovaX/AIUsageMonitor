using AIUsageMonitor.Services;
using AIUsageMonitor.Models;
using System.Security.Cryptography;
using System.Text;

// Synthetic fixture in the previous release's on-disk format.
static string LegacyToken(string value)
{
    using var aes = Aes.Create();
    aes.Key = SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{Environment.MachineName}|{Environment.UserName}|AIUsageMonitor.Tokens.v1"));
    var data = aes.EncryptCbc(Encoding.UTF8.GetBytes(value), aes.IV);
    return $"enc1:{Convert.ToBase64String(aes.IV)}:{Convert.ToBase64String(data)}";
}

static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}

var root = AppDataPaths.DataDirectory;
Directory.CreateDirectory(root);
try
{
    string FileFor(string file) => Path.Combine(root, file);
    var viewPath = FileFor("workspace_view.json");
    var views = new WorkspaceViewOptionsStore(viewPath);
    Check(views.Load() == new WorkspaceViewOptions() && !File.Exists(viewPath), "Initial view defaults");
    var selectedView = new WorkspaceViewOptions(AiProvider.Codex, true, true, false, 4);
    views.Save(selectedView);
    await views.PendingSave;
    Check(new WorkspaceViewOptionsStore(viewPath).Load() == selectedView, "View options lost after restart");
    using (var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(viewPath)))
        Check(json.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet().SetEquals(
            ["ProviderFilter", "AttentionOnly", "PaidOnly", "GroupByProvider", "SortIndex"]), "Unexpected view data");
    for (int i = 0; i < 20; i++) views.Save(selectedView with { SortIndex = i % 5 });
    views.Save(new());
    await views.PendingSave;
    Check(views.Load() == new WorkspaceViewOptions(), "A prior write overrode reset");
    File.WriteAllText(viewPath, """{"ProviderFilter":2,"SortIndex":99,"PaidOnly":true}""");
    Check(views.Load() == new WorkspaceViewOptions(PaidOnly: true), "Unknown service, sort or missing defaults");
    File.WriteAllText(viewPath, "{");
    Check(views.Load() == new WorkspaceViewOptions(), "Malformed view data");
    Console.WriteLine("PASS view defaults, persistence, field allowlist, rapid changes, reset and recovery");
    bool Pending() => Directory.EnumerateFiles(root, "cleanup-*.json").Any();
    var google = FileFor("accounts.json");
    var codex = FileFor("codex_accounts.json");
    var store = new TokenStorageService();
    var records = FileFor("tokens.json");
    File.WriteAllText(records, """{"old":{"AccessToken":"test-access","RefreshToken":"test-refresh"},"bad":{"AccessToken":"enc1:?"}}""");
    var old = await store.LoadTokensAsync("old");
    Check(old.AccessToken == "test-access" && old.RefreshToken == "test-refresh", "Migration read");
    await store.SaveAccountTokensAsync([("old", "updated", null), ("bad", "", null)]);
    Check((await store.LoadTokensAsync("old")).RefreshToken == "test-refresh", "Lost refresh token");
    var upgraded = File.ReadAllText(records);
    Check(!upgraded.Contains("test-") && upgraded.Contains("os2:") && upgraded.Contains("enc1:?"), "Migration clobbered record");
    await store.SaveAccountTokensAsync([("old", "updated", null)]);
    Check(File.ReadAllText(records) == upgraded, "Unchanged tokens rewritten");
    await new TokenStorageService().SaveTokensAsync("old", "replaced", null);
    await store.SaveAccountTokensAsync([("old", "updated", null)]);
    Check((await new TokenStorageService().LoadTokensAsync("old")).AccessToken == "updated", "Stale token cache");
    Console.WriteLine("PASS unchanged token reuse and external record change");
    var legacy = new CloudAccount { email = "test@example.invalid", credits = 17, CreditsReported = true,
        last_updated = DateTime.UtcNow.AddHours(-1), quotas = [new()] };
    File.WriteAllText(google, JsonFileUtility.Serialize(new[] { legacy }));
    await JsonFileUtility.WriteAsync(records, new Dictionary<string, TokenStorageService.StoredTokenSet>
    {
        [legacy.id] = new() { AccessToken = LegacyToken("prior"), RefreshToken = LegacyToken("retain") }
    });
    var manager = new AccountManagerService(store);
    await manager.LoadAccountsAsync();
    Check(manager.Accounts.Single().refresh_token == "retain" && !File.ReadAllText(records).Contains("enc1:"), "Legacy login migration");
    await manager.SaveLoginAsync(new() { email = legacy.email, access_token = "renewed" });
    var restarted = new AccountManagerService(new TokenStorageService());
    await restarted.LoadAccountsAsync();
    Check(restarted.Accounts.Single() is { access_token: "renewed", refresh_token: "retain" } refreshed &&
        refreshed.id == legacy.id && refreshed.credits == 17 && refreshed.CreditsReported == true &&
        refreshed.quotas.Count == 1 && refreshed.last_updated == legacy.last_updated &&
        manager.Accounts.Single().last_updated == legacy.last_updated, "Reconnect lost prior profile or quota");
    File.Move(google, google + ".saved");
    Directory.CreateDirectory(google);
    try { await manager.SaveLoginAsync(new() { email = legacy.email, access_token = "failed" }); throw new Exception("Ignored write failure"); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    Directory.Delete(google);
    File.Move(google + ".saved", google);
    Check((await store.LoadTokensAsync(legacy.id)).AccessToken == "renewed" && manager.Accounts.Single().access_token == "renewed",
        "Failed write changed committed Google login");

    var other = new CloudAccount { email = "other@example.invalid", access_token = "other-access" };
    await manager.SaveLoginAsync(other);
    var damaged = JsonFileUtility.Read<Dictionary<string, TokenStorageService.StoredTokenSet>>(records)!;
    damaged[legacy.id].AccessToken = "os2:invalid";
    await JsonFileUtility.WriteAsync(records, damaged);
    var relink = new AccountManagerService(new TokenStorageService());
    await relink.LoadAccountsAsync();
    var linked = relink.Accounts.Single(a => a.id == legacy.id);
    var identity = new UserInfo { email = legacy.email, name = "verified" };
    var fresh = new TokenResponse { access_token = "fresh", refresh_token = "fresh-refresh" };

    try { await relink.SaveMetadataLoginAsync(linked, new() { email = other.email }, fresh); throw new Exception("Identity switch"); }
    catch (InvalidDataException) { }
    File.Move(google, google + ".saved");
    Directory.CreateDirectory(google);
    try { await relink.SaveMetadataLoginAsync(linked, identity, fresh); throw new Exception("Ignored metadata save failure"); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    Directory.Delete(google);
    File.Move(google + ".saved", google);
    Check(linked.name != "verified" && linked.access_token != "fresh" &&
        JsonFileUtility.Read<Dictionary<string, TokenStorageService.StoredTokenSet>>(records)![legacy.id].AccessToken == "os2:invalid",
        "Reconnect published uncommitted login");
    await relink.SaveMetadataLoginAsync(linked, identity, new() { access_token = "access-only" });
    Check(linked.refresh_token == "retain" && (await store.LoadTokensAsync(legacy.id)).RefreshToken == "retain",
        "Failed to recover valid refresh token after access token damage");
    await relink.SaveMetadataLoginAsync(linked, identity, fresh);
    await relink.SaveMetadataLoginAsync(linked, identity, new() { access_token = "renewed-access" });
    Check((await store.LoadTokensAsync(legacy.id)).RefreshToken == "fresh-refresh", "Lost valid refresh token");
    var damagedRefresh = JsonFileUtility.Read<Dictionary<string, TokenStorageService.StoredTokenSet>>(records)!;
    damagedRefresh[legacy.id].RefreshToken = "os2:invalid";
    await JsonFileUtility.WriteAsync(records, damagedRefresh);
    var beforeRelink = File.ReadAllText(records);
    var recovery = new AccountManagerService(new TokenStorageService());
    await recovery.LoadAccountsAsync();
    var damagedRow = recovery.Accounts.Single(a => a.id == legacy.id);
    try
    {
        await recovery.SaveMetadataLoginAsync(damagedRow, identity, new() { access_token = "access-only" });
        throw new Exception("Accepted a damaged refresh token");
    }
    catch (InvalidDataException) { }
    Check(File.ReadAllText(records) == beforeRelink && string.IsNullOrEmpty(damagedRow.access_token),
        "Failed reconnect changed credentials");
    await recovery.SaveMetadataLoginAsync(damagedRow, identity, fresh);
    relink = recovery;
    var stamp = DateTime.UtcNow;
    relink.Accounts.Single(a => a.id == other.id).last_updated = stamp;
    await relink.SaveAccountsAsync();
    var reread = new AccountManagerService(new TokenStorageService());
    await reread.LoadAccountsAsync();
    Check(reread.Accounts.Single(a => a.id == legacy.id) is { name: "verified", access_token: "fresh", refresh_token: "fresh-refresh",
        credits: 17, quotas.Count: 1 } && reread.Accounts.Single(a => a.id == other.id) is { access_token: "other-access" } intact &&
        intact.last_updated == stamp, "Google reconnect lost metadata or modified another login");
    Console.WriteLine("PASS metadata reconnect, damaged record, mismatch, rollback, independent account save");

    // A Mac without a keychain access group can keep a verified login in memory.
    var sessionRow = reread.Accounts.Single(a => a.id == legacy.id);
    var previousStore = File.ReadAllText(records);
    var transient = new TokenResponse { access_token = "session-test-access", refresh_token = "session-test-refresh" };
    try
    {
        await reread.SaveMetadataLoginAsync(sessionRow, new() { email = other.email }, transient, sessionOnly: true);
        throw new Exception("Accepted a different Google identity for the session");
    }
    catch (InvalidDataException) { }
    await reread.SaveMetadataLoginAsync(sessionRow, identity, transient, sessionOnly: true);
    sessionRow.plan_type = "Pro";
    await reread.SaveAccountsAsync();
    Check(sessionRow.GoogleSessionOnly && sessionRow.access_token == transient.access_token &&
        !File.ReadAllText(google).Contains("session-test-") && File.ReadAllText(records) == previousStore,
        "Session credentials escaped memory or replaced stored credentials");
    var afterSession = new AccountManagerService(new TokenStorageService());
    await afterSession.LoadAccountsAsync();
    Check(afterSession.Accounts.Single(a => a.id == legacy.id) is { GoogleSessionOnly: false,
        access_token: "fresh", refresh_token: "fresh-refresh", plan_type: "Pro" },
        "Session login survived a restart or lost plan data");
    Console.WriteLine("PASS session-only metadata, account isolation, no credential writes and restart");

    var cliManager = new CodexAccountManagerService(store);
    var row = new CodexAccount { email = "cli@example.invalid" };
    var cliProfile = Guid.NewGuid();
    Directory.CreateDirectory(codex);
    try { await cliManager.SaveCliLoginAsync(row, cliProfile, "plus"); throw new Exception("Ignored CLI write failure"); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    Directory.Delete(codex);
    Check(row.CliProfileId == null && cliManager.Accounts.Count == 0, "Published uncommitted CLI profile");
    await cliManager.SaveCliLoginAsync(row, cliProfile, "plus");
    var existingEnd = DateTimeOffset.UtcNow.AddDays(3);
    row.SubscriptionUntil = existingEnd;
    File.Move(codex, codex + ".saved");
    Directory.CreateDirectory(codex);
    try { await cliManager.SaveCliLoginAsync(row, Guid.NewGuid(), "pro"); throw new Exception("Ignored reconnect failure"); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    Directory.Delete(codex);
    File.Move(codex + ".saved", codex);
    Check(row.CliProfileId == cliProfile && row.plan_type == "plus" && row.SubscriptionUntil == existingEnd,
        "Failed reconnect changed the live profile or subscription date");
    var cliRestarted = new CodexAccountManagerService(store);
    await cliRestarted.LoadAccountsAsync();
    Check(cliRestarted.Accounts.Single().CliProfileId == cliProfile, "CLI profile changed");
    Console.WriteLine("PASS enc1 migration, Google/Codex login persistence and failed-write rollback");
    var aliases = new WorkspaceAliases();
    var agy = new AntigravityProfiles(root);
    AccountCleanup Cleanup() => new(store, aliases.RemoveAsync,
        key => Task.Run(() => LocalAppData.DeleteProfile(key)), agy.Remove);
    var first = Guid.NewGuid().ToString();
    var second = Guid.NewGuid().ToString();
    var profile = Guid.NewGuid();
    var g = new ProviderAccount(AiProvider.Antigravity, first);
    var c = new ProviderAccount(AiProvider.Codex, second);
    // A queued deletion cannot reappear when an earlier write resumes.
    var sameId = new ProviderAccount(AiProvider.Codex, first);
    await Task.WhenAll(aliases.SaveAsync(g, "first"), aliases.SaveAsync(c, "second"),
        aliases.SaveAsync(sameId, "temporary"), aliases.RemoveAsync(sameId.Provider, sameId.Id));
    var afterSave = new WorkspaceAliases();
    Check(afterSave.Read(g) == "first" && afterSave.Read(c) == "second" && afterSave.Read(sameId) == null,
        "Concurrent alias edits lost a different provider or restored a deletion");
    var aliasPath = FileFor("account_aliases.json");
    var previousAliases = File.ReadAllBytes(aliasPath);
    File.WriteAllText(aliasPath, "{");
    try { await aliases.SaveAsync(g, "unexpected"); throw new Exception("Clobbered unreadable alias data"); }
    catch (System.Text.Json.JsonException) { }
    Check(aliases.Read(g) == "first" && aliases.Read(c) == "second" && File.ReadAllText(aliasPath) == "{",
        "Failed alias edit changed memory or disk");
    File.WriteAllBytes(aliasPath, previousAliases);
    Console.WriteLine("PASS concurrent alias edits, scoped deletion, reload and corrupt-store rollback");
    foreach (string key in new[] { first, second, "legacy", "other" })
        await store.SaveTokensAsync(key, key, null);
    async Task<bool> HasToken(string key) => (await store.LoadTokensAsync(key)).AccessToken == key;
    try
    {
        await store.CommitLoginAsync(first, "replacement", null, () => throw new IOException());
        throw new Exception("Ignored failed account commit");
    }
    catch (IOException) { }
    Check(await HasToken(first) && await HasToken(second), "Failed login overwrote tokens");
    var agyHome = FileFor(Path.Combine("agy-profiles", Guid.Parse(first).ToString("N")));
    Directory.CreateDirectory(agyHome);
    File.WriteAllText(Path.Combine(agyHome, "last-connection"), "test");
    var codexHome = LocalAppData.ProfileDirectory(profile);
    Directory.CreateDirectory(codexHome);
    File.WriteAllText(Path.Combine(codexHome, "auth.json"), "{}");
    await JsonFileUtility.WriteAsync(google, new[] { new { id = first } });
    var owners = new[] { second, "other" }.Select(id => new { id, CliProfileId = profile, account_id = "legacy" }).ToArray();
    await JsonFileUtility.WriteAsync(codex, owners);
    var target = new AccountCleanup.Target(g.Provider, first);
    try { await Cleanup().RemoveAsync(target, () => throw new IOException()); throw new Exception("Ignored write failure"); }
    catch (IOException) { }

    // A failed account write leaves a receipt for a login that still exists.
    // A damaged ID in either file must not turn that rollback into a deletion.
    var receipt = Directory.EnumerateFiles(root, "cleanup-*.json").Single();
    var receiptJson = File.ReadAllText(receipt);
    var ownerJson = File.ReadAllText(google);
    byte[] CorruptId(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        bytes[bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(first))] = 0xff;
        return bytes;
    }
    async Task CheckDeferredAsync()
    {
        try { await Cleanup().RetryAsync(); throw new Exception("Accepted unreadable cleanup data"); }
        catch (AggregateException) { }
        Check(File.Exists(receipt) && aliases.Read(g) == "first" && Directory.Exists(agyHome) && await HasToken(first),
            "Unreadable cleanup data lost a pending receipt or a live login");
    }
    var corruptOwner = CorruptId(ownerJson);
    foreach (var bytes in new byte[][] { [], corruptOwner, [.. Encoding.UTF8.Preamble, .. corruptOwner] })
    {
        File.WriteAllBytes(google, bytes);
        Check((await AccountFileReader.ReadAsync(false)).Incomplete, "Unreadable owner accepted at startup");
        await CheckDeferredAsync();
    }
    foreach (var encoding in new[] { Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32, Encoding.UTF8 })
    {
        File.WriteAllText(google, ownerJson, encoding);
        Check(await AccountFileReader.ReadTextAsync(google) == ownerJson, "Valid BOM changed the owner");
    }
    File.WriteAllBytes(receipt, [.. Encoding.UTF8.Preamble, .. CorruptId(receiptJson)]);
    await CheckDeferredAsync();
    File.WriteAllText(receipt, receiptJson, Encoding.UTF8);
    await Cleanup().RetryAsync();
    Check(!Pending() && aliases.Read(g) == "first" && Directory.Exists(agyHome) && await HasToken(first), "Write rollback");
    Console.WriteLine("PASS strict owner and receipt decoding, deferred cleanup and retry after repair");

    var tokenPath = FileFor("tokens.json");
    var saved = File.ReadAllText(tokenPath);
    File.WriteAllText(tokenPath, "{");
    try { await Cleanup().RemoveAsync(target, () => File.WriteAllTextAsync(google, "[]")); throw new Exception("Ignored token failure"); }
    catch (AggregateException) { }
    Check(Pending() && !Directory.Exists(agyHome) && aliases.Read(g) == null && File.ReadAllText(tokenPath) == "{", "Independent cleanup");
    File.WriteAllText(tokenPath, saved);
    await Cleanup().RetryAsync();
    Check(!Pending() && !await HasToken(first) && await HasToken(second) && new WorkspaceAliases().Read(g) == null, "Retry after restart");

    await Cleanup().RemoveAsync(new(c.Provider, second, profile, "legacy"), () => JsonFileUtility.WriteAsync(codex, owners.Skip(1)));
    Check(!await HasToken(second) && aliases.Read(c) == null && await HasToken("legacy") && Directory.Exists(codexHome), "Shared profile and token");
    await Cleanup().RemoveAsync(new(c.Provider, "other", profile, "legacy"), () => File.WriteAllTextAsync(codex, "[]"));
    Check(!Directory.Exists(codexHome) && !await HasToken("legacy") && !await HasToken("other") && !Pending(), "Last owner cleanup");
    Console.WriteLine("PASS account removal, aliases, CLI folders, legacy tokens, shared owners, write rollback, partial failure and retry");
#if !WINDOWS
    var vault = Microsoft.Maui.Storage.SecureStorage.Default;
    const string protectionKey = "AIUsageMonitor.Protection.v2";
    var originalKey = await vault.GetAsync(protectionKey);
    Check(originalKey != null, "Account removal cleared the shared protection key");
    await vault.SetAsync("unrelated", "preserve");
    LocalAppData.Reset();
    vault.BlockRemoval = true;
    try { ProtectedSecret.RemoveKeyAfterReset(); throw new Exception("Ignored vault removal failure"); }
    catch (IOException) { }
    vault.BlockRemoval = false;
    ProtectedSecret.RemoveKeyAfterReset();
    ProtectedSecret.RemoveKeyAfterReset();
    Check(await vault.GetAsync(protectionKey) == null && await vault.GetAsync("unrelated") == "preserve",
        "Reset removed the wrong vault entries");
    ProtectedSecret.Seal("new", "test");
    Check(await vault.GetAsync(protectionKey) is { } nextKey && nextKey != originalKey, "Reset retained the cached key");
    Console.WriteLine("PASS full reset, scoped vault deletion, retry, empty vault and fresh key");
#endif
}
finally { LocalAppData.Reset(); }

namespace AIUsageMonitor.Services
{
    internal record ProviderAccount(AiProvider Provider, string Id);
    internal static class FileSystem { internal static string AppDataDirectory => AppContext.BaseDirectory; }
    internal static class CodexCliService
    {
        internal static Task<DateTimeOffset?> ReadSubscriptionUntilAsync(Guid profile, string? email, string? plan, CancellationToken token = default) =>
            Task.FromResult<DateTimeOffset?>(null);
    }
    internal static class AppDataPaths
    {
        internal static string UserDataDirectory { get; } = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        internal static string DataDirectory => Path.Combine(UserDataDirectory, "data");
        internal static string GetDataFilePath(string file, string? previous = null) => Path.Combine(DataDirectory, file);
    }
}
