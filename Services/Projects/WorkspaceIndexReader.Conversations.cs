#if WINDOWS_PROJECTS || MAC_PERSONAL
using System.Globalization;
using System.Text.Json;

namespace AIUsageMonitor.Services;

internal readonly record struct IndexedConversation(Guid Id, string Source, DateTimeOffset UpdatedAt,
    string? Title, bool IsBusy, string? Rollout, string? CreatorUser, string? CreatorAccount)
{
    // Record-generated text would include identifiers, a local path and the title.
    public override string ToString() => nameof(IndexedConversation);
    internal bool Paginated { get; init; }
}

internal static partial class WorkspaceIndexReader
{
    internal static IndexedConversation[] ReadConversations(string databaseFile, WorkspaceIndexKind kind,
        string folder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // The desktop Antigravity store is not a CLI session store.
        if (kind is not (WorkspaceIndexKind.Codex or WorkspaceIndexKind.AntigravityCli)) return [];
        return ReadIndex<IndexedConversation>(databaseFile, kind, token, snapshot =>
        {
            if (!LocalPath(folder)) return [];
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            return kind == WorkspaceIndexKind.Codex
                ? CodexConversations(snapshot, root) : AgyConversations(snapshot, root);
        });
    }

    private static bool SameFolder(string? path, string root) => path != null &&
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).Equals(root,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static HashSet<string> Columns(Snapshot snapshot, string pragma)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        snapshot.Query(pragma, row =>
        {
            if (names.Count >= 256) throw new InvalidDataException();
            if (snapshot.Field(row, 1, 128) is { } name) names.Add(name);
        });
        return names;
    }

    // Recovery must never look through unrelated chat titles in the managed profile.
    internal static IndexedConversation ReadContextDestination(string home, string folder, Guid id, CancellationToken token)
    {
        if (id == Guid.Empty || !LocalPath(folder) ||
            WorkspaceDiscovery.StateDatabase(home, token) is not { } database) throw new InvalidDataException();
        var rows = ReadIndex<IndexedConversation>(database, WorkspaceIndexKind.Codex, token, snapshot =>
            CodexConversations(snapshot, Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), id));
        return rows is [var destination] && destination.Id == id ? destination : throw new InvalidDataException();
    }

    private static IndexedConversation[] CodexConversations(Snapshot snapshot, string root, Guid? destination = null)
    {
        // Older schemas lack the more precise timestamp and ownership fields.
        // Only these constant expressions enter SQL. Keep path comparisons in
        // managed code to handle extended Windows paths and Unicode case.
        var columns = Columns(snapshot, "PRAGMA table_info(threads)");
        string Optional(string column) => columns.Contains(column) ? column : "NULL";
        string title = columns.Contains("title") && columns.Contains("first_user_message")
            ? "CASE WHEN trim(title) <> trim(coalesce(first_user_message, '')) THEN title END" : "NULL";
        string only = destination is Guid thread
            ? $"AND id = '{thread:D}' AND thread_source = 'ai_deck_context'" : "";
        string caption = destination == null ? $"coalesce(nullif(trim({Optional("name")}), ''), {title})" : "NULL";
        string query = $"""
            SELECT id, source, cwd, rollout_path, updated_at, {Optional("updated_at_ms")},
                   {caption},
                   {Optional("creator_user_id")}, {Optional("creator_account_id")}, {Optional("history_mode")}
            FROM threads
            WHERE archived = 0 AND source IN ('cli', 'vscode')
              {only}
              AND nullif({Optional("attached_thread_parent_id")}, '') IS NULL
              AND coalesce({Optional("thread_source")}, '') NOT LIKE '%subagent%'
              AND coalesce({Optional("thread_source")}, '') NOT LIKE '%sub_agent%'
            ORDER BY updated_at DESC LIMIT 8192
            """;
        var rows = new List<IndexedConversation>();
        var seen = new HashSet<Guid>();
        snapshot.Query(query, row =>
        {
            string? Field(int col, int limit = 64) => snapshot.Field(row, col, limit);
            if (!SameFolder(CodexPath(Field(2, 16_384)), root)) return;
            string? source = Field(1);
            if (source is not ("cli" or "vscode") ||
                !Guid.TryParseExact(Field(0), "D", out var id) || id == Guid.Empty ||
                CodexPath(Field(3, 16_384)) is not { } rollout) return;
            if (!seen.Add(id)) throw new InvalidDataException();
            DateTimeOffset updated;
            if (long.TryParse(Field(5), CultureInfo.InvariantCulture, out var ms) && ms is > 0 and <= 253402300799999)
                updated = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            else if (long.TryParse(Field(4), CultureInfo.InvariantCulture, out var seconds) && seconds is > 0 and <= 253402300799)
                updated = DateTimeOffset.FromUnixTimeSeconds(seconds);
            else return;
            rows.Add(new(id, source, updated, Field(6, 2048), false, rollout,
                snapshot.Field(row, 7, 512, strict: true), snapshot.Field(row, 8, 512, strict: true))
                { Paginated = Field(9) == "paginated" });
        }, () => rows.Count >= MaxRows);
        return rows.ToArray();
    }

    private static IndexedConversation[] AgyConversations(Snapshot snapshot, string root)
    {
        // A busy or foreign descendant also makes its root unavailable. Read
        // all parent links before filtering, and reject a truncated graph.
        var columns = Columns(snapshot, "PRAGMA table_info(conversation_summaries)");
        string Flag(string column) => columns.Contains(column) ? $"coalesce({column}, 0)" : "0";
        string query = $"""
            SELECT conversation_id, parent_conversation_id, spawner_conversation_id, source, project_id,
                   workspace_uris, last_modified_time, app_data_dir, status,
                   {Flag("killed")}, {Flag("not_fully_idle")}, {Flag("has_waiting_steps")},
                   {(columns.Contains("title") ? "title" : "NULL")}
            FROM conversation_summaries LIMIT 8193
            """;
        var parents = new Dictionary<Guid, Guid>();
        var roots = new List<IndexedConversation>();
        var excluded = new HashSet<Guid>();
        var busy = new HashSet<Guid>();
        snapshot.Query(query, row =>
        {
            string? Field(int col, int limit = 128) => snapshot.Field(row, col, limit);
            if (parents.Count >= 8192 || !Guid.TryParseExact(Field(0), "D", out var id) || id == Guid.Empty)
                throw new InvalidDataException();
            var direct = snapshot.Field(row, 1, 64, strict: true);
            var spawner = snapshot.Field(row, 2, 64, strict: true);
            Guid parent = Guid.Empty;
            if ((direct != null && spawner != null && direct != spawner) ||
                ((direct ?? spawner) is { } link && (!Guid.TryParseExact(link, "D", out parent) || parent == Guid.Empty)) ||
                !parents.TryAdd(id, parent)) throw new InvalidDataException();

            var status = Field(8);
            var source = snapshot.Field(row, 3, 128, strict: true);
            if (Field(7) != "antigravity-cli" ||
                !(source == "antigravity-cli" || source == null && Field(4) == "default-cli-project") ||
                Field(9) != "0" || Field(10) is not ("0" or "1") || Field(11) is not ("0" or "1") ||
                status == null || !status.StartsWith("CASCADE_RUN_STATUS_", StringComparison.Ordinal) ||
                !SingleWorkspace(Field(5, 65_536), root) ||
                !DateTimeOffset.TryParse(Field(6), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ||
                date <= DateTimeOffset.UnixEpoch)
            {
                excluded.Add(id);
                return;
            }
            if (status != "CASCADE_RUN_STATUS_IDLE" || Field(10) != "0" || Field(11) != "0") busy.Add(id);
            if (parent == Guid.Empty)
                roots.Add(new(id, "antigravity-cli", date, Field(12, 2048), false, null, null, null));
        });
        void MarkAncestors(HashSet<Guid> ids)
        {
            var pending = new Queue<Guid>(ids);
            while (pending.TryDequeue(out var id))
            {
                snapshot.CheckCancellation();
                if (parents.TryGetValue(id, out var parent) && parent != Guid.Empty && ids.Add(parent))
                    pending.Enqueue(parent);
            }
        }
        MarkAncestors(excluded);
        MarkAncestors(busy);
        return roots.Where(row => !excluded.Contains(row.Id))
            .Select(row => row with { IsBusy = busy.Contains(row.Id) }).ToArray();
    }

    private static bool SingleWorkspace(string? json, string root)
    {
        if (json == null) return false;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
            var array = doc.RootElement;
            return array.ValueKind == JsonValueKind.Array && array.GetArrayLength() == 1 &&
                array[0].ValueKind == JsonValueKind.String && SameFolder(Decode(array[0].GetString()!), root);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            return false;
        }
    }
}
#endif
