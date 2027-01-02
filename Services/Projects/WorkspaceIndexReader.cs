#if WINDOWS_PROJECTS || MAC_PERSONAL
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AIUsageMonitor.Services;

internal enum WorkspaceIndexKind { Codex, AntigravityApp, AntigravityCli }
internal readonly record struct WorkspaceIndexRow(string Path, DateTimeOffset? UpdatedAt);

// Indexes are hints, never proof of identity or permission to resume a session.
// Discovery and conversation lookup share one read-only SQLite boundary.
internal static partial class WorkspaceIndexReader
{
    private const int MaxRows = 4096;
    private static readonly Lazy<Sqlite> Library = new(() => new Sqlite());

    internal static IReadOnlyList<WorkspaceIndexRow> Read(string databaseFile, WorkspaceIndexKind kind,
        CancellationToken token) =>
        ReadIndex(databaseFile, kind, token, snapshot => ReadRows(snapshot, kind));

    private static T[] ReadIndex<T>(string databaseFile, WorkspaceIndexKind kind,
        CancellationToken token, Func<Snapshot, T[]> read)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!Enum.IsDefined(kind) || !LocalPath(databaseFile)) return [];
            var file = new FileInfo(databaseFile);
            if (!file.Exists || Redirected(file)) return [];
            for (var dir = file.Directory; dir != null; dir = dir.Parent)
                if (Redirected(dir)) return [];

            // Closed indexes use immutable mode so SQLite never creates a WAL or
            // SHM. A live WAL needs both existing sidecars for a current snapshot.
            using var wal = Sidecar(file.FullName + "-wal");
            using var shm = Sidecar(file.FullName + "-shm");
            using var journal = Sidecar(file.FullName + "-journal");
            // A truncate checkpoint can leave an active writer with an empty WAL.
            bool live = wal != null && shm != null;
            if (journal != null || !live && wal is { Length: > 0 }) return [];
            using var guard = file.Open(FileMode.Open, FileAccess.Read, live ? FileShare.ReadWrite : FileShare.Read);
            if (!live && new FileInfo(file.FullName + "-wal") is { Exists: true, Length: > 0 }) return [];

            var uri = new Uri(file.FullName).AbsoluteUri + (live ? "?mode=ro" : "?mode=ro&immutable=1");
            var sql = Library.Value;
            nint db = 0;
            try
            {
                const int readOnlyUri = 0x01 | 0x40;
                if (sql.Open(uri, out db, readOnlyUri, 0) != 0) return [];
                // Interrupt long scans/sorts inside sqlite3_step as well as checking
                // between rows. Dispose the callback before closing the connection.
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
                budget.CancelAfter(TimeSpan.FromSeconds(2));
                using var cancellation = budget.Token.Register(() => sql.Interrupt(db));
                var rows = read(new Snapshot(sql, db, budget.Token));
                budget.Token.ThrowIfCancellationRequested();
                return rows;
            }
            finally
            {
                if (db != 0) sql.Close(db);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException or FormatException or DllNotFoundException
            or EntryPointNotFoundException or BadImageFormatException)
        {
            token.ThrowIfCancellationRequested();
            return [];
        }
    }

    private static bool Redirected(FileSystemInfo file) =>
        file.LinkTarget != null || file.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static FileStream? Sidecar(string path)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget != null || file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException();
        return file.Exists ? file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null;
    }

    private sealed class Snapshot(Sqlite sql, nint db, CancellationToken token)
    {
        private int _remaining = 8 * 1024 * 1024;
        internal void CheckCancellation() => token.ThrowIfCancellationRequested();

        internal string? Field(nint statement, int column, int max, bool strict = false)
        {
            var ptr = sql.Text(statement, column);
            int bytes = sql.Bytes(statement, column);
            if (ptr == 0 || bytes <= 0) return null;
            if (bytes > max)
            {
                if (strict) throw new InvalidDataException();
                return null;
            }
            _remaining -= bytes;
            if (_remaining < 0) throw new InvalidDataException();
            return Marshal.PtrToStringUTF8(ptr, bytes);
        }

        internal bool Query(string query, Action<nint> read, Func<bool>? full = null)
        {
            token.ThrowIfCancellationRequested();
            if (sql.Prepare(db, query, -1, out var statement, 0) != 0) return false;
            try
            {
                while (full?.Invoke() != true)
                {
                    int status = sql.Step(statement);
                    token.ThrowIfCancellationRequested();
                    if (status == 101) break; // SQLITE_DONE
                    if (status != 100) throw new InvalidDataException(); // SQLITE_ROW
                    read(statement);
                }
                return true;
            }
            finally { sql.FinalizeStatement(statement); }
        }
    }

    private static string? CodexPath(string? path)
    {
        if (path == null) return null;
        if (OperatingSystem.IsWindows() && path.StartsWith(@"\\?\", StringComparison.Ordinal))
            path = path[4..];
        return LocalPath(path) ? path : null;
    }

    private static WorkspaceIndexRow[] ReadRows(Snapshot snapshot, WorkspaceIndexKind kind)
    {
        var rows = new List<WorkspaceIndexRow>();
        bool Query(string query, Action<nint> read) => snapshot.Query(query, read, () => rows.Count >= MaxRows);
        string? Field(nint statement, int column, int max) => snapshot.Field(statement, column, max);

        void Codex(nint statement, bool milliseconds)
        {
            if (CodexPath(Field(statement, 0, 16_384)) is not { } path) return;
            DateTimeOffset? date = null;
            if (long.TryParse(Field(statement, 1, 20), CultureInfo.InvariantCulture, out long value) && value > 0)
            {
                if (milliseconds && value <= 253402300799999) date = DateTimeOffset.FromUnixTimeMilliseconds(value);
                if (!milliseconds && value <= 253402300799) date = DateTimeOffset.FromUnixTimeSeconds(value);
            }
            rows.Add(new(path, date));
        }

        if (kind == WorkspaceIndexKind.Codex)
        {
            if (!Query("""
                SELECT r.path, p.updated_at_ms FROM project_roots r
                LEFT JOIN projects p ON p.id = r.project_id
                ORDER BY p.updated_at_ms DESC LIMIT 2048
                """, s => Codex(s, true)))
                Query("SELECT path, NULL FROM project_roots LIMIT 2048", s => Codex(s, true));
            Query("""
                SELECT cwd, updated_at FROM threads
                WHERE archived = 0 AND source NOT LIKE '%subagent%' AND source NOT LIKE '%sub_agent%'
                ORDER BY updated_at DESC LIMIT 4096
                """, s => Codex(s, false));
        }
        else
        {
            // The desktop and CLI schemas differ elsewhere, including parent links.
            Query("""
                SELECT workspace_uris, last_modified_time FROM conversation_summaries
                ORDER BY last_modified_time DESC LIMIT 4096
                """, statement =>
            {
                if (Field(statement, 0, 65_536) is not { } json) return;
                DateTimeOffset? updated = DateTimeOffset.TryParse(Field(statement, 1, 96),
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var date) && date > DateTimeOffset.UnixEpoch ? date : null;
                try
                {
                    using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
                    if (document.RootElement.ValueKind != JsonValueKind.Array) return;
                    foreach (var element in document.RootElement.EnumerateArray())
                    {
                        snapshot.CheckCancellation();
                        if (rows.Count == MaxRows) break;
                        if (element.ValueKind == JsonValueKind.String && Decode(element.GetString()!) is { } path)
                            rows.Add(new(path, updated));
                    }
                }
                catch (JsonException) { }
                catch (InvalidOperationException) { } // Unpaired UTF-16 escape in a JSON string.
            });
        }
        return rows.ToArray();
    }

    internal static bool LocalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Any(char.IsControl)) return false;
        if (OperatingSystem.IsWindows())
        {
            if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
                path[2] is not ('/' or '\\') || path.AsSpan(2).Contains(':')) return false;
            path = path.Replace('/', '\\');
        }
        else if (path.StartsWith("//", StringComparison.Ordinal)) return false;
        return Path.GetFullPath(path) == path;
    }

    private static string? Decode(string raw)
    {
        // Antigravity also stores Windows drive separators as file:///c%3A/...
        // Normalize just that colon before Uri classifies the path.
        if (OperatingSystem.IsWindows() && raw.Length > 12 && char.IsAsciiLetter(raw[8]) &&
            raw.AsSpan(9, 4).Equals("%3A/", StringComparison.OrdinalIgnoreCase))
            raw = raw[..9] + ":" + raw[12..];
        if (raw.Length is <= 8 or > 16_384 || !raw.StartsWith("file:///", StringComparison.OrdinalIgnoreCase) ||
            raw[8] == '/' || raw.IndexOfAny(['?', '#', '\\']) >= 0 ||
            raw.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("%5c", StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(raw, UriKind.Absolute, out var uri) || !uri.IsFile || uri.Host.Length != 0) return null;
        // IsWellFormedOriginalString rejects some valid escaped Unicode paths with
        // spaces. Check the escapes directly, including invalid UTF-8 sequences
        // that UnescapeDataString would otherwise keep as literal percent signs.
        int percentSigns = 0;
        for (int i = 8; i < raw.Length; i++)
        {
            if (char.IsControl(raw[i]) || char.IsWhiteSpace(raw[i])) return null;
            if (raw[i] != '%') continue;
            if (!Uri.IsHexEncoding(raw, i)) return null;
            if (raw[i + 1] == '2' && raw[i + 2] == '5') percentSigns++;
            i += 2;
        }
        // Reject path traversal even when Uri normalized it to a plausible folder.
        var literal = Uri.UnescapeDataString(raw[(OperatingSystem.IsWindows() ? 8 : 7)..])
            .Replace('/', Path.DirectorySeparatorChar);
        return literal.AsSpan().Count('%') == percentSigns && literal == uri.LocalPath && LocalPath(literal)
            ? literal : null;
    }

    // Resolve once from the OS; generic net10.0 test hosts have no platform defines.
    private sealed class Sqlite
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int OpenDb([MarshalAs(UnmanagedType.LPUTF8Str)] string uri, out nint db, int flags, nint vfs);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int PrepareSql(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string query,
            int bytes, out nint statement, nint tail);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int Call(nint handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void Cancel(nint db);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate nint GetText(nint statement, int index);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int GetBytes(nint statement, int index);

        internal readonly OpenDb Open;
        internal readonly PrepareSql Prepare;
        internal readonly Call Step, FinalizeStatement, Close;
        internal readonly Cancel Interrupt;
        internal readonly GetText Text;
        internal readonly GetBytes Bytes;

        internal Sqlite()
        {
            string name = OperatingSystem.IsWindows() ? "winsqlite3.dll" :
                OperatingSystem.IsMacCatalyst() || OperatingSystem.IsMacOS() ? "/usr/lib/libsqlite3.dylib" : "libsqlite3.so.0";
            var library = NativeLibrary.Load(name, typeof(Sqlite).Assembly, DllImportSearchPath.System32);
            T Bind<T>(string symbol) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, symbol));
            Open = Bind<OpenDb>("sqlite3_open_v2");
            Prepare = Bind<PrepareSql>("sqlite3_prepare_v2");
            Step = Bind<Call>("sqlite3_step");
            FinalizeStatement = Bind<Call>("sqlite3_finalize");
            Close = Bind<Call>("sqlite3_close");
            Interrupt = Bind<Cancel>("sqlite3_interrupt");
            Text = Bind<GetText>("sqlite3_column_text");
            Bytes = Bind<GetBytes>("sqlite3_column_bytes");
        }
    }
}
#endif
