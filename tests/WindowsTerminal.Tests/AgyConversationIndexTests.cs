using System.Runtime.InteropServices;
using System.Text.Json;
using AIUsageMonitor.Services;

internal static class AgyConversationIndexTests
{
    internal static void Run(string fixture)
    {
        var home = Path.Combine(fixture, "index-home");
        var directory = Directory.CreateDirectory(Path.Combine(home, ".gemini", "antigravity-cli")).FullName;
        var db = Path.Combine(directory, "conversation_summaries.db");
        var project = Directory.CreateDirectory(Path.Combine(fixture, "한글 & % # ' project")).FullName;
        var other = Directory.CreateDirectory(project + "-other").FullName;
        var uri = new Uri(project).AbsoluteUri;
        var otherUri = new Uri(other).AbsoluteUri;
        static string List(params string[] values) => JsonSerializer.Serialize(values);
        var current = List(uri);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var sibling = Guid.NewGuid();
        var mixed = Guid.NewGuid();
        var child = Guid.NewGuid();
        const string timestamp = "2027-01-01 22:26:14.7802898+00:00";
        static string Row(Guid id, string folders, Guid? parent = null, string source = "antigravity-cli",
            string projectId = "default-cli-project", string time = timestamp, string directory = "antigravity-cli",
            string status = "CASCADE_RUN_STATUS_IDLE", Guid? spawner = null) =>
            $"""
             INSERT INTO conversation_summaries VALUES ('{id:D}','{parent:D}','{spawner:D}',
                 '{source}','{projectId}','{folders.Replace("'", "''")}','{time}','{directory}','{status}');
             """;
        static void Check(bool value, string message)
        {
            if (!value) throw new Exception(message);
        }

        Check(AgyConversationIndex.Read(home, project).Length == 0 && !File.Exists(db), "Created a missing index");
        Execute(db, $"""
            CREATE TABLE conversation_summaries(conversation_id TEXT, parent_conversation_id TEXT,
                spawner_conversation_id TEXT, source TEXT, project_id TEXT, workspace_uris TEXT, last_modified_time TEXT,
                app_data_dir TEXT, status TEXT);
            {Row(first, current)}
            {Row(Guid.NewGuid(), current, first)}
            {Row(second, List(uri + "/"), source: "", time: "2026-01-01 00:00:00+00:00")}
            {Row(sibling, List(otherUri))}
            {Row(Guid.NewGuid(), List(otherUri), child)}
            {Row(child, current, mixed)}
            {Row(mixed, current)}
            {Row(Guid.NewGuid(), current, source: "ide")}
            {Row(Guid.NewGuid(), current, directory: "ide")}
            {Row(Guid.NewGuid(), current, status: "CASCADE_RUN_STATUS_RUNNING")}
            {Row(Guid.NewGuid(), current, spawner: second)}
            {Row(Guid.NewGuid(), current, source: "", projectId: "ide")}
            {Row(Guid.NewGuid(), current, time: "unknown")}
            {Row(Guid.NewGuid(), List(uri, otherUri))}
            {Row(Guid.NewGuid(), List(uri + "#suffix"))}
            {Row(Guid.NewGuid(), List(uri + "/child/.."))}
            {Row(Guid.NewGuid(), List(uri.Replace("project", "PROJECT")))}
            {Row(Guid.NewGuid(), List(uri + "%2F"))}
            {Row(Guid.NewGuid(), uri)}
            {Row(Guid.NewGuid(), "[]")}
            """);

        var before = File.ReadAllBytes(db);
        var result = AgyConversationIndex.Read(home, project);
        Check(result is [var a, var b] && a.Id == first && b.Id == second &&
              a.UpdatedAt == new DateTimeOffset(2027, 1, 1, 22, 26, 14, TimeSpan.Zero).AddTicks(7802898),
              "Wrong project, child tree, ambiguous URI, source or date");
        Check(AgyConversationIndex.Read(home, other) is [var otherItem] && otherItem.Id == sibling,
            "Project isolation failed");
        Check(AgyConversationIndex.Read(fixture, project).Length == 0, "Crossed profile boundary");
        Check(before.SequenceEqual(File.ReadAllBytes(db)) && Directory.GetFiles(directory).Length == 1,
            "Read altered a closed index");
        using (File.Open(db, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check(AgyConversationIndex.Read(home, project).Length == 0, "Locked index accepted");

        try
        {
            var redirected = Path.Combine(fixture, "index-link");
            Directory.CreateSymbolicLink(redirected, home);
            Check(AgyConversationIndex.Read(redirected, project).Length == 0, "Followed a redirected profile");
            File.CreateSymbolicLink(db + "-wal", db);
            Check(AgyConversationIndex.Read(home, project).Length == 0, "Followed a redirected sidecar");
            File.Delete(db + "-wal");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException io && (io.HResult & 0xffff) == 1314)
        {
            Console.WriteLine("SKIP agy index symbolic links require the Windows create-link privilege");
        }

        Execute(db, $"PRAGMA journal_mode=WAL; {Row(Guid.NewGuid(), List(otherUri), first)}", () =>
        {
            Check(File.Exists(db + "-wal") && AgyConversationIndex.Read(home, project) is [var remaining] &&
                remaining.Id == second, "Missed a cross-folder child in the live WAL");
        });
        Execute(db, Row(second, current));
        Check(AgyConversationIndex.Read(home, project).Length == 0, "Ambiguous duplicate IDs accepted");
        Execute(db, "DROP TABLE conversation_summaries;");
        Check(AgyConversationIndex.Read(home, project).Length == 0, "Unexpected schema accepted");
        Console.WriteLine("PASS read-only agy metadata, exact profile/folder, descendant checks, WAL and unknown schema");
    }

    private static void Execute(string path, string sql, Action? whileOpen = null)
    {
        int result = sqlite3_open(path, out var db);
        try
        {
            if (result != 0 || sqlite3_exec(db, sql, 0, 0, 0) != 0)
                throw new Exception("Could not prepare synthetic agy index");
            whileOpen?.Invoke();
        }
        finally
        {
            if (db != 0) sqlite3_close(db);
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
        nint callback, nint arg, nint error);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(nint db);
}
