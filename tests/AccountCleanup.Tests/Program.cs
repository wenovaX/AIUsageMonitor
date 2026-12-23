using AIUsageMonitor.Services;

static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}

var root = AppDataPaths.DataDirectory;
Directory.CreateDirectory(root);
try
{
    string FileFor(string file) => Path.Combine(root, file);
    bool Pending() => Directory.EnumerateFiles(root, "cleanup-*.json").Any();
    var google = FileFor("accounts.json");
    var codex = FileFor("codex_accounts.json");
    var store = new TokenStorageService();
    var aliases = new WorkspaceAliases();
    var agy = new AntigravityProfiles(root);
    AccountCleanup Cleanup() => new(store, aliases.Remove,
        key => Task.Run(() => LocalAppData.DeleteProfile(key)), agy.Remove);
    var first = Guid.NewGuid().ToString();
    var second = Guid.NewGuid().ToString();
    var profile = Guid.NewGuid();
    var g = new ProviderAccount(AiProvider.Antigravity, first);
    var c = new ProviderAccount(AiProvider.Codex, second);
    aliases.Save(g, "first");
    aliases.Save(c, "second");
    foreach (string key in new[] { first, second, "legacy", "other" })
        await store.SaveTokensAsync(key, key, null);
    async Task<bool> HasToken(string key) => (await store.LoadTokensAsync(key)).AccessToken == key;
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
    await Cleanup().RetryAsync();
    Check(!Pending() && aliases.Read(g) == "first" && Directory.Exists(agyHome) && await HasToken(first), "Write rollback");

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
}
finally { LocalAppData.Reset(); }

namespace AIUsageMonitor.Services
{
    internal record ProviderAccount(AiProvider Provider, string Id);
    internal static class AppDataPaths
    {
        internal static string UserDataDirectory { get; } = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        internal static string DataDirectory => Path.Combine(UserDataDirectory, "data");
        internal static string GetDataFilePath(string file) => Path.Combine(DataDirectory, file);
    }
}
namespace Microsoft.Maui.Storage
{
    internal sealed class SecureStorage
    {
        public static SecureStorage Default { get; } = new();
        public Task<string?> GetAsync(string key) => Task.FromResult<string?>(null);
        public bool Remove(string key) => false;
    }
}
