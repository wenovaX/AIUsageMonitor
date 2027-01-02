using System.Runtime.InteropServices;
using System.Text.Json;
using AIUsageMonitor.Services;

internal static class WorkspaceIndexReaderTests
{
    internal static void Run()
    {
        string work = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"index-{Guid.NewGuid():N}")).FullName;
        try
        {
            var project = Directory.CreateDirectory(Path.Combine(work, "한글 # % & ' project")).FullName;
            var session = Directory.CreateDirectory(Path.Combine(work, "session")).FullName;
            var excluded = Directory.CreateDirectory(Path.Combine(work, "excluded")).FullName;
            string codex = Path.Combine(work, "state.sqlite");
            string agy = Path.Combine(work, "conversation_summaries.db");
            Check(WorkspaceIndexReader.Read(codex, WorkspaceIndexKind.Codex, default).Count == 0 && !File.Exists(codex),
                "Missing database created");

            var date = DateTimeOffset.FromUnixTimeSeconds(1_750_000_000);
            var cwd = OperatingSystem.IsWindows() ? @"\\?\" + session : session;
            Execute(codex, $"""
                CREATE TABLE projects(id TEXT, updated_at_ms INTEGER);
                CREATE TABLE project_roots(project_id TEXT, path TEXT);
                CREATE TABLE threads(cwd TEXT, archived INTEGER, source TEXT, updated_at INTEGER);
                INSERT INTO projects VALUES ('p', {date.ToUnixTimeMilliseconds()});
                INSERT INTO project_roots VALUES ('p', {Sql(project)});
                INSERT INTO threads VALUES ({Sql(cwd)}, 0, 'cli', {date.ToUnixTimeSeconds()}),
                    ({Sql(excluded)}, 1, 'cli', 100), ({Sql(excluded)}, 0, 'subAgent', 200),
                    ({Sql(excluded)}, 0, 'sub_agent', 200);
                """);
            var rows = ReadUnchanged(codex, WorkspaceIndexKind.Codex);
            Check(rows.Count == 2 && rows.Contains(new WorkspaceIndexRow(project, date)) &&
                rows.Contains(new WorkspaceIndexRow(session, date)), "Codex roots, thread filters or date units");

            // Both generations support these two fields. Desktop indexes can lack spawner_conversation_id.
            string folder = new Uri(project).AbsoluteUri;
            if (OperatingSystem.IsWindows()) folder = folder[..9] + "%3a" + folder[10..];
            string multiple = JsonSerializer.Serialize(new[] { folder, new Uri(session).AbsoluteUri });
            string invalid = JsonSerializer.Serialize(new[] { "file://remote/share", "https://example.com/",
                folder + "#fragment", folder + "%2Fchild", folder + "/../elsewhere", folder + "%zz", folder + "%FF" });
            Execute(agy, $"""
                CREATE TABLE conversation_summaries(workspace_uris TEXT, last_modified_time TEXT);
                INSERT INTO conversation_summaries VALUES ('[bad', ''), ('null', ''), ({Sql(invalid)}, ''),
                    ({Sql(multiple)}, '{date:O}');
                """);
            foreach (var kind in new[] { WorkspaceIndexKind.AntigravityApp, WorkspaceIndexKind.AntigravityCli })
            {
                var found = ReadUnchanged(agy, kind);
                Check(found.Count == 2 && found.Contains(new WorkspaceIndexRow(project, date)) &&
                    found.Contains(new WorkspaceIndexRow(session, date)), "Antigravity folder decoding and filtering");
            }

            Execute(codex, $"PRAGMA journal_mode=WAL; INSERT INTO threads VALUES ({Sql(excluded)}, 0, 'cli', 300);",
                () => Check(WorkspaceIndexReader.Read(codex, WorkspaceIndexKind.Codex, default)
                    .Any(r => r.Path == excluded), "Committed WAL entry not visible"));
            Execute(codex, "PRAGMA wal_checkpoint(TRUNCATE);",
                () => Check(WorkspaceIndexReader.Read(codex, WorkspaceIndexKind.Codex, default).Count == 3,
                    "Truncated WAL with an open writer lost the index"));
            Check(ReadUnchanged(codex, WorkspaceIndexKind.Codex).Count == 3, "Closed WAL index not readable");
            try
            {
                WorkspaceIndexReader.Read(codex, WorkspaceIndexKind.Codex, new CancellationToken(true));
                throw new Exception("Pre-cancelled scan ran");
            }
            catch (OperationCanceledException) { }
            Execute(codex, "DROP TABLE projects; DROP TABLE threads;");
            Check(ReadUnchanged(codex, WorkspaceIndexKind.Codex) is [{ UpdatedAt: null, Path: var oldPath }] &&
                oldPath == project, "Older project index without timestamps");
            Execute(agy, "DROP TABLE conversation_summaries;");
            Check(ReadUnchanged(agy, WorkspaceIndexKind.AntigravityApp).Count == 0, "Unexpected schema accepted");
            Console.WriteLine("PASS workspace indexes, multiple folders, source filters, WAL, cancellation and read-only access");
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    private static IReadOnlyList<WorkspaceIndexRow> ReadUnchanged(string path, WorkspaceIndexKind kind)
    {
        var before = File.ReadAllBytes(path);
        var rows = WorkspaceIndexReader.Read(path, kind, default);
        Check(before.SequenceEqual(File.ReadAllBytes(path)) &&
            !Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "-*").Any(),
            "Index read changed the database or left sidecars");
        return rows;
    }

    internal static void Check(bool pass, string failure)
    {
        if (!pass) throw new Exception(failure);
    }

    internal static string Sql(string value) => "'" + value.Replace("'", "''") + "'";

    internal static void Execute(string path, string sql, Action? whileOpen = null)
    {
        string library = OperatingSystem.IsWindows() ? "winsqlite3.dll" :
            OperatingSystem.IsMacOS() ? "/usr/lib/libsqlite3.dylib" : "libsqlite3.so.0";
        var handle = NativeLibrary.Load(library, typeof(WorkspaceIndexReaderTests).Assembly, DllImportSearchPath.System32);
        T Bind<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(handle, name));
        nint db = 0;
        try
        {
            Check(Bind<Open>("sqlite3_open")(path, out db) == 0 &&
                Bind<Exec>("sqlite3_exec")(db, sql, 0, 0, 0) == 0, "Could not create synthetic index");
            whileOpen?.Invoke();
        }
        finally
        {
            if (db != 0) Bind<Close>("sqlite3_close")(db);
            NativeLibrary.Free(handle);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, nint callback, nint arg, nint error);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Close(nint db);
}
