#if WINDOWS_PROJECTS || MAC_PERSONAL
using System.Globalization;
using System.Text.Json;

namespace AIUsageMonitor.Services;

internal readonly record struct CodexHistoryVersion(Guid Revision, long Bytes)
{
    public override string ToString() => nameof(CodexHistoryVersion);
}

internal static partial class WorkspaceIndexReader
{
    // Starting a server in the original home could rotate its login. Read the
    // CLI's paginated projection instead. Never infer turns from raw rollouts.
    private static string HistoryFile(string root) => Path.Combine(root, "thread_history_1.sqlite");

    internal static Dictionary<Guid, CodexHistoryVersion> ContextVersions(string root,
        IEnumerable<Guid> ids, CancellationToken token)
    {
        var result = new Dictionary<Guid, CodexHistoryVersion>();
        foreach (var group in ids.Distinct().Chunk(256))
        {
            string values = string.Join(",", group.Select(id => $"'{id:D}'"));
            var versions = ReadIndex(HistoryFile(root), WorkspaceIndexKind.Codex, token,
                snapshot => Versions(snapshot, values));
            foreach (var pair in versions) result.Add(pair.Key, pair.Value);
        }
        return result;
    }

    private static KeyValuePair<Guid, CodexHistoryVersion>[] Versions(Snapshot snapshot, string values)
    {
        var result = new Dictionary<Guid, CodexHistoryVersion>();
        if (!snapshot.Query($"""
            SELECT thread_id, items_revision, items_revision_byte_offset
            FROM thread_history_projection_state
            WHERE thread_id IN ({values}) AND items_revision_byte_offset = next_rollout_byte_offset
            """, s =>
            {
                if (Guid.TryParseExact(snapshot.Field(s, 0, 36), "D", out var thread) &&
                    Guid.TryParseExact(snapshot.Field(s, 1, 32), "N", out var revision) && revision != Guid.Empty &&
                    long.TryParse(snapshot.Field(s, 2, 20), CultureInfo.InvariantCulture, out var bytes) && bytes > 0)
                    result.Add(thread, new(revision, bytes));
            })) return [];
        return result.ToArray();
    }

    // Called under the source lease only after consent. All pages, turn bounds
    // and the revision come from a single read transaction. Only canonical GUIDs
    // and local integer offsets enter SQL, never values supplied by an item.
    internal static CodexContextBatch ReadContext(string root, Guid thread,
        CodexHistoryVersion expected, CancellationToken token)
    {
        var exchanges = ReadIndex<CodexExchange>(HistoryFile(root), WorkspaceIndexKind.Codex, token, snapshot =>
        {
            if (!snapshot.Query("BEGIN", _ => { }) ||
                Versions(snapshot, $"'{thread:D}'") is not [{ Key: var id, Value: var version }] ||
                id != thread || version != expected) throw new InvalidDataException();
            var turns = new List<(Guid Id, string? First, string? Last)>();
            if (!snapshot.Query($"""
                SELECT turn_id, status, error_json, first_user_item_id, final_agent_item_id
                FROM thread_turns WHERE thread_id = '{thread:D}'
                ORDER BY rollout_ordinal DESC LIMIT {CodexContextLimits.MaxExchanges}
                """, s =>
                {
                    if (!Guid.TryParseExact(snapshot.Field(s, 0, 36), "D", out var turn) || turn == Guid.Empty ||
                        turns.Any(t => t.Id == turn)) throw new InvalidDataException();
                    // An interrupted turn is a boundary, never skip over it.
                    if (snapshot.Field(s, 1, 32) != "completed" || snapshot.Field(s, 2, 4096, true) != null)
                        turns.Add((turn, null, null));
                    else turns.Add((turn, snapshot.Field(s, 3, 512), snapshot.Field(s, 4, 512)));
                })) throw new InvalidDataException();

            var recent = new List<CodexExchange>();
            int remaining = CodexContextLimits.MaxUtf8Bytes;
            foreach (var (turn, first, last) in turns)
            {
                if (first == null || last == null || remaining == 0) break;
                string turnId = turn.ToString("D");
                // The adapter returns completed tasks on this SQLite worker.
                var entries = CodexTurnPages.ReadAsync(turnId, (cursor, ct) =>
                    Task.FromResult(HistoryPage(snapshot, thread, turn, cursor, ct)), token).GetAwaiter().GetResult();
                if (entries.Length < 2 || entries[0].GetProperty("item").GetProperty("id").GetString() != first ||
                    entries[^1].GetProperty("item").GetProperty("id").GetString() != last)
                    throw new InvalidDataException();
                if (CodexTurnReader.Read(turnId, entries) is not { } exchange) break;
                if (exchange.Utf8Bytes > remaining) break;
                recent.Add(exchange);
                remaining -= exchange.Utf8Bytes;
            }
            return recent.ToArray();
        });
        if (exchanges.Length == 0) throw new CodexCliException("external_chats.context_empty");
        return new(CodexContextWindow.Select(exchanges, CodexContextLimits.MaxExchanges, CodexContextLimits.MaxUtf8Bytes));
    }

    private static JsonElement HistoryPage(Snapshot snapshot, Guid thread, Guid turn, string? cursor,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int offset = cursor == null ? 0 : int.Parse(cursor, CultureInfo.InvariantCulture);
        const int pageSize = CodexContextLimits.MaxItemsPerTurn / CodexContextLimits.MaxPagesPerTurn;
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("data");
            int count = 0;
            if (!snapshot.Query($"""
                SELECT item_id, item_type, item_json FROM thread_items
                WHERE thread_id = '{thread:D}' AND turn_id = '{turn:D}'
                  AND item_type IN ('userMessage', 'agentMessage')
                ORDER BY rollout_ordinal LIMIT {pageSize + 1} OFFSET {offset}
                """, s =>
                {
                    if (++count > pageSize) return;
                    using var json = JsonDocument.Parse(snapshot.Field(s, 2, 512 * 1024, true) ?? throw new InvalidDataException());
                    var item = json.RootElement;
                    if (item.ValueKind != JsonValueKind.Object ||
                        !item.TryGetProperty("id", out var id) || id.GetString() != snapshot.Field(s, 0, 512) ||
                        !item.TryGetProperty("type", out var type) || type.GetString() != snapshot.Field(s, 1, 32))
                        throw new InvalidDataException();
                    writer.WriteStartObject();
                    writer.WriteString("turnId", turn);
                    writer.WritePropertyName("item");
                    item.WriteTo(writer);
                    writer.WriteEndObject();
                })) throw new InvalidDataException();
            writer.WriteEndArray();
            if (count > pageSize) writer.WriteString("nextCursor", (offset + pageSize).ToString(CultureInfo.InvariantCulture));
            writer.WriteEndObject();
        }
        using var page = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, checked((int)buffer.Length)));
        return page.RootElement.Clone();
    }
}
#endif
