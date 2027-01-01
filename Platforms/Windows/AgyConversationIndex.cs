#if WINDOWS_PROJECTS
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AIUsageMonitor.Services;

// Folder metadata only. The caller also verifies the profile and intersects these
// IDs with the CLI's current idle conversations before offering or using them.
internal static class AgyConversationIndex
{
    internal static TerminalConversation[] Read(string home, string folder)
    {
        try
        {
            if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(home) ||
                !WindowsCliTerminal.IsDirectDirectory(folder)) return [];
            var directory = Path.Combine(home, ".gemini", "antigravity-cli");
            if (!WindowsCliTerminal.IsDirectDirectory(directory)) return [];
            var file = new FileInfo(Path.Combine(directory, "conversation_summaries.db"));
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return [];

            // A live WAL must participate in the SQLite snapshot. When it is
            // empty, exclude writers and avoid creating SQLite sidecars at all.
            using var wal = OpenSidecar(file.FullName + "-wal");
            using var shm = OpenSidecar(file.FullName + "-shm");
            using var journal = OpenSidecar(file.FullName + "-journal");
            bool live = wal is { Length: > 0 };
            if (journal != null || (live && shm == null)) return [];
            using var guard = file.Open(FileMode.Open, FileAccess.Read, live ? FileShare.ReadWrite : FileShare.Read);
            if (!live && new FileInfo(file.FullName + "-wal") is { Exists: true, Length: > 0 }) return [];
            var uri = new Uri(file.FullName).AbsoluteUri + (live ? "?mode=ro" : "?mode=ro&immutable=1");
            const int readOnlyUri = 0x01 | 0x40; // SQLITE_OPEN_READONLY | SQLITE_OPEN_URI
            nint db = 0, statement = 0;
            try
            {
                if (sqlite3_open_v2(uri, out db, readOnlyUri, 0) != 0 ||
                    sqlite3_prepare_v2(db, Query, -1, out statement, 0) != 0) return [];
                return ReadRows(statement, Path.TrimEndingDirectorySeparator(folder));
            }
            finally
            {
                if (statement != 0) sqlite3_finalize(statement);
                if (db != 0) sqlite3_close(db);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or FormatException or DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }
    }

    private static FileStream? OpenSidecar(string path)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget != null || (file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            throw new InvalidDataException();
        return file.Exists ? file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null;
    }

    private const string Query = """
        SELECT conversation_id, parent_conversation_id, spawner_conversation_id, source, project_id,
               workspace_uris, last_modified_time, app_data_dir, status
        FROM conversation_summaries
        """;

    private static TerminalConversation[] ReadRows(nint statement, string folder)
    {
        string Field(int index)
        {
            var text = sqlite3_column_text(statement, index);
            var length = sqlite3_column_bytes(statement, index);
            if (text == 0 || length is < 0 or > 65536) throw new InvalidDataException();
            return Marshal.PtrToStringUTF8(text, length)!;
        }

        var parents = new Dictionary<Guid, Guid>();
        var roots = new Dictionary<Guid, TerminalConversation>();
        var excluded = new Queue<Guid>();
        int step;
        while ((step = sqlite3_step(statement)) == 100) // SQLITE_ROW
        {
            if (parents.Count >= 8192 || !Guid.TryParseExact(Field(0), "D", out var id) || id == Guid.Empty)
                return [];
            var parent = Guid.Empty;
            var parentId = Field(1);
            // agy 1.6.4 also marks a standalone --print session non_top_level.
            // Use explicit parent links and the CLI's own idle status instead.
            var spawner = Field(2);
            if (parentId.Length == 0) parentId = spawner;
            else if (spawner.Length > 0 && spawner != parentId) return [];
            if (parentId.Length > 0 && (!Guid.TryParseExact(parentId, "D", out parent) || parent == Guid.Empty))
                return [];
            if (!parents.TryAdd(id, parent)) return [];
            var source = Field(3);
            if (Field(7) != "antigravity-cli" || Field(8) != "CASCADE_RUN_STATUS_IDLE" ||
                !(source == "antigravity-cli" || source == "" && Field(4) == "default-cli-project") ||
                !MatchesFolder(Field(5), folder))
            {
                excluded.Enqueue(id);
                continue;
            }
            if (parent == Guid.Empty &&
                DateTimeOffset.TryParse(Field(6), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal,
                    out var updated) && updated > DateTimeOffset.UnixEpoch)
                roots.Add(id, new(id, updated));
        }
        if (step != 101) return []; // SQLITE_DONE

        // A CLI operation on a root can include its entire tree. Propagate
        // exclusions up every generation, visiting even cyclic data only once.
        while (excluded.TryDequeue(out var id))
        {
            roots.Remove(id);
            if (parents.Remove(id, out var parent) && parent != Guid.Empty) excluded.Enqueue(parent);
        }
        return roots.Values.OrderByDescending(item => item.UpdatedAt).ThenBy(item => item.Id).ToArray();
    }

    private static bool MatchesFolder(string json, string folder)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var array = document.RootElement;
            if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() != 1 ||
                array[0].ValueKind != JsonValueKind.String) return false;
            var raw = array[0].GetString()!;
            if (!raw.StartsWith("file:///", StringComparison.OrdinalIgnoreCase) ||
                raw.IndexOfAny(['?', '#', '\\']) >= 0 || raw.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
                raw.Contains("%5c", StringComparison.OrdinalIgnoreCase) ||
                !Uri.TryCreate(raw, UriKind.Absolute, out var uri) || !uri.IsFile || uri.IsUnc) return false;
            // Check before URI normalization too, so "alias/../target" is not accepted.
            var literal = Uri.UnescapeDataString(raw[8..]).Replace('/', Path.DirectorySeparatorChar);
            return Path.TrimEndingDirectorySeparator(literal).Equals(folder, StringComparison.Ordinal) &&
                   Path.TrimEndingDirectorySeparator(uri.LocalPath).Equals(folder, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or UriFormatException)
        {
            return false;
        }
    }

    private const string SQLite = "winsqlite3.dll";
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(SQLite, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string uri, out nint db, int flags, nint vfs);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(SQLite, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
        int length, out nint statement, nint tail);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(SQLite, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(nint statement);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(SQLite, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint sqlite3_column_text(nint statement, int index);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(SQLite, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(nint statement, int index);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(SQLite, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(nint statement);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(SQLite, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(nint db);
}
#endif
