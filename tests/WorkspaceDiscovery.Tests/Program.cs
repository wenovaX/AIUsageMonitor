using System.Text.Json;
using AIUsageMonitor.Services;
using static WorkspaceIndexReaderTests;

// An explicit, aggregate-only diagnostic. The ordinary test run uses synthetic profiles.
if (args is ["--probe"])
{
    var results = WorkspaceDiscovery.ForUser().Find([], _ => true, default);
    int codex = results.Count(r => r.Sources.HasFlag(WorkspaceSources.Codex));
    int agy = results.Count(r => r.Sources.HasFlag(WorkspaceSources.Antigravity));
    Console.WriteLine($"Codex={codex} Antigravity={agy} Shared={codex + agy - results.Length} Total={results.Length}");
    return;
}

WorkspaceIndexReaderTests.Run();
ConversationIndexTests.Run();
string work = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"scan-{Guid.NewGuid():N}")).FullName;
try
{
    string Folder(string relative) => Directory.CreateDirectory(Path.Combine(work, relative)).FullName;
    string home = Folder("home"), codex = Folder("home/.codex"), gemini = Folder("home/.gemini");
    string app = Folder("home/.gemini/antigravity"), cli = Folder("home/.gemini/antigravity-cli");
    string shared = Folder("repo/Alpha"), single = Folder("repo/Beta"), appOnly = Folder("repo/Gamma");
    string cliOnly = Folder("repo/Delta"), registered = Folder("registered"), stale = Folder("old-db");
    string data = Folder("local/userdata"), managed = Folder("local/managed");
    string auth = Path.Combine(codex, "auth.json"), history = Path.Combine(Folder("home/.codex/sessions"), "mock.jsonl");
    File.WriteAllText(auth, "login fixture");
    File.WriteAllText(history, "session fixture");
    bool Allowed(string path) => ProjectFolderPolicy.Allows(path, false, managed, data);

    Codex(codex, "state.sqlite", stale);
    Codex(codex, "state_9.sqlite", stale);
    Codex(codex, "state_10.sqlite", shared, single, registered, home, codex, gemini, app, cli,
        Folder("home/.codex/sessions"), data, Folder("local/userdata/secret"), managed, Folder("local/managed/job"),
        Path.Combine(work, "missing"), Path.Combine(single, "..", "old-db"), "relative");
    Agy(app, (shared, 400), (appOnly, 150), (registered, 500));
    Agy(cli, (shared + Path.DirectorySeparatorChar, 300), (cliOnly, 250));

    var scan = new WorkspaceDiscovery(home, null, null, null, null);
    var rows = scan.Find([null, registered + Path.DirectorySeparatorChar], Allowed, default);
    Check(rows.Select(r => r.Path).SequenceEqual([shared, cliOnly, appOnly, single]),
        "Default sources, numeric state version, exclusions or sort order");
    Check(rows[0].Sources == (WorkspaceSources.Antigravity | WorkspaceSources.Codex) &&
        rows[0].UpdatedAt == DateTimeOffset.FromUnixTimeSeconds(400), "Overlap lost a source or latest time");
    Check(rows[0].Name == "Alpha" && rows[0].Matches(WorkspaceSources.All, " ALPHA ") &&
        rows[0].Matches(WorkspaceSources.Codex, "repo") && rows[0].Matches(WorkspaceSources.Antigravity, "pha") &&
        !rows[1].Matches(WorkspaceSources.Codex, "") && !rows[3].Matches(WorkspaceSources.Antigravity, "") &&
        !rows[0].Matches(WorkspaceSources.All, "missing"), "Provider or path search");

    string custom = Folder("custom"), envDb = Folder("env-db"), configDb = Folder("설정 # db");
    string customApp = Folder("custom-app"), customCli = Folder("custom-cli");
    string customRoot = Folder("repo/custom"), envRoot = Folder("repo/env"), configRoot = Folder("repo/config");
    Codex(custom, "state.sqlite", customRoot);
    Codex(envDb, "state_1.sqlite", envRoot);
    Codex(configDb, "state_1.sqlite", configRoot, custom, configDb, customApp, customCli);
    Agy(customApp, (single, 200));
    Agy(customCli, (shared, 300));
    void CheckLocations(string? sqlite, string expected)
    {
        var customScan = new WorkspaceDiscovery(home, custom, sqlite, customApp, customCli);
        Check(customScan.Find([], Allowed, default).Select(r => r.Path).SequenceEqual([shared, single, expected]),
            "Custom roots or sqlite_home precedence");
    }
    CheckLocations(null, customRoot);
    var independent = new WorkspaceDiscovery(home, Path.Combine(work, "no-profile"), envDb, "relative", "relative");
    Check(independent.Find([], Allowed, default) is [{ Path: var configured }] && configured == envRoot,
        "Separate CODEX_SQLITE_HOME requires a profile");
    string config = Path.Combine(custom, "config.toml");
    File.WriteAllText(config, $"[nested]\nsqlite_home = {JsonSerializer.Serialize(configDb)}");
    CheckLocations(envDb, envRoot);
    File.WriteAllText(config, $"# sqlite_home = 'ignore'\nsqlite_home = {JsonSerializer.Serialize(configDb)} # active");
    CheckLocations(envDb, configRoot);
    if (OperatingSystem.IsWindows())
    {
        File.WriteAllText(config, $"sqlite_home = '{configDb.Replace('\\', '/')}'");
        var mixed = new WorkspaceDiscovery(home, custom.Replace('\\', '/'), null, customApp.Replace('\\', '/'), customCli);
        Check(mixed.Find([], Allowed, default).Select(r => r.Path).SequenceEqual([shared, single, configRoot]),
            "Slash-style settings exposed a protected source");
    }
    var unavailable = new WorkspaceDiscovery(home, "relative", null, customApp, "relative");
    Check(unavailable.Find([], Allowed, default) is [{ Path: var only }] && only == single,
        "An invalid provider blocked the rest or scanned fallback data");

    using var cancel = new CancellationTokenSource();
    try
    {
        scan.Find([], _ => { cancel.Cancel(); return true; }, cancel.Token);
        throw new Exception("Cancelled enumeration returned partial results");
    }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    Check(File.ReadAllText(auth) == "login fixture" && File.ReadAllText(history) == "session fixture",
        "Login or session data changed during discovery");
    Console.WriteLine("PASS discovery locations, deduplication, recency, filters, boundaries and cancellation");
}
finally { Directory.Delete(work, recursive: true); }

static void Codex(string home, string name, params string[] paths)
{
    var values = string.Join(',', paths.Select((p, i) => $"({Sql(p)}, 0, 'cli', {100 + i})"));
    Execute(Path.Combine(home, name), $"CREATE TABLE threads(cwd, archived, source, updated_at); INSERT INTO threads VALUES {values};");
}

static void Agy(string home, params (string Path, int Time)[] rows)
{
    var values = string.Join(',', rows.Select(row =>
        $"({Sql(JsonSerializer.Serialize(new[] { new Uri(row.Path).AbsoluteUri }))}, '{DateTimeOffset.FromUnixTimeSeconds(row.Time):O}')"));
    Execute(Path.Combine(home, "conversation_summaries.db"),
        $"CREATE TABLE conversation_summaries(workspace_uris, last_modified_time); INSERT INTO conversation_summaries VALUES {values};");
}
