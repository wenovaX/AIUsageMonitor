using System.Text.Json;
using AIUsageMonitor.Services;
using static WorkspaceIndexReaderTests;

internal static class ConversationIndexTests
{
    internal static void Run()
    {
        var dir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"chats-{Guid.NewGuid():N}"));
        try
        {
            var folder = dir.CreateSubdirectory("한글 # % ' studio").FullName;
            var other = dir.CreateSubdirectory("한글 # % ' studio-other").FullName;
            var root = OperatingSystem.IsWindows() ? folder.ToUpperInvariant() : folder;
            string codex = Path.Combine(dir.FullName, "threads.sqlite");
            string agy = Path.Combine(dir.FullName, "summaries.db");
            string rollout = Path.Combine(dir.FullName, "rollout.jsonl");
            string Prefix(string path) => OperatingSystem.IsWindows() ? @"\\?\" + path : path;
            var date = DateTimeOffset.FromUnixTimeSeconds(1_750_000_000);
            var appId = Guid.NewGuid();
            var cliId = Guid.NewGuid();
            IndexedConversation[] Codex() =>
                WorkspaceIndexReader.ReadConversations(codex, WorkspaceIndexKind.Codex, root, default);
            IndexedConversation[] Agy() =>
                WorkspaceIndexReader.ReadConversations(agy, WorkspaceIndexKind.AntigravityCli, root, default);

            Check(Codex().Length == 0 && !File.Exists(codex), "Missing chat database created");
            Execute(codex, $"""
                CREATE TABLE threads(id, cwd, source, rollout_path, archived DEFAULT 0, updated_at DEFAULT 1750000000,
                    updated_at_ms, name, title, first_user_message, creator_user_id, creator_account_id,
                    thread_source, attached_thread_parent_id);
                INSERT INTO threads(id, cwd, source, rollout_path, updated_at_ms, name, title, creator_user_id, creator_account_id)
                    VALUES ('{appId}', {Sql(Prefix(folder))}, 'vscode', {Sql(Prefix(rollout))}, 1750000000234, 'Named', 'Other', 'user', 'account');
                INSERT INTO threads(id, cwd, source, rollout_path, title, first_user_message)
                    VALUES ('{cliId}', {Sql(folder)}, 'cli', {Sql(rollout)}, 'private', 'private');
                INSERT INTO threads(id, cwd, source, rollout_path, archived, thread_source, attached_thread_parent_id) VALUES
                    ('{Guid.NewGuid()}', {Sql(other)}, 'cli', {Sql(rollout)}, 0, NULL, NULL),
                    ('{Guid.NewGuid()}', {Sql(folder)}, 'cli', {Sql(rollout)}, 1, NULL, NULL),
                    ('{Guid.NewGuid()}', {Sql(folder)}, 'cli', {Sql(rollout)}, 0, 'subAgent', NULL),
                    ('{Guid.NewGuid()}', {Sql(folder)}, 'vscode', {Sql(rollout)}, 0, NULL, '{appId}'),
                    ('{Guid.NewGuid()}', {Sql(folder)}, 'other', {Sql(rollout)}, 0, NULL, NULL),
                    ('{Guid.NewGuid()}', {Sql(folder)}, 'cli', '../bad.jsonl', 0, NULL, NULL),
                    ('bad-id', {Sql(folder)}, 'cli', {Sql(rollout)}, 0, NULL, NULL);
                """);
            var before = File.ReadAllBytes(codex);
            var rows = Codex();
            Check(rows.Length == 2 &&
                rows.Contains(new(appId, "vscode", date.AddMilliseconds(234), "Named", false, rollout, "user", "account")) &&
                rows.Contains(new(cliId, "cli", date, null, false, rollout, null, null)), "Codex conversation filtering or attribution");
            Check(before.SequenceEqual(File.ReadAllBytes(codex)) && !File.Exists(rollout), "Chat read wrote source data");
            Execute(codex, "PRAGMA journal_mode=WAL; UPDATE threads SET title='Renamed' WHERE source='cli';", () =>
                Check(Codex().Any(row => row.Id == cliId && row.Title == "Renamed"), "Live conversation WAL not read"));
            Execute(codex, "PRAGMA wal_checkpoint(TRUNCATE);", () =>
                Check(Codex().Length == 2, "Conversation lookup ignored open truncated WAL"));
            Execute(codex, $"""
                DROP TABLE threads;
                CREATE TABLE threads(id, cwd, source, archived, updated_at, rollout_path);
                INSERT INTO threads VALUES ('{cliId}', {Sql(folder)}, 'cli', 0, 1750000000, {Sql(rollout)});
                """);
            Check(Codex() is [{ CreatorUser: null, CreatorAccount: null, Title: null }], "Optional Codex fields became mandatory");

            string uri = new Uri(folder).AbsoluteUri;
            if (OperatingSystem.IsWindows()) uri = uri[..9] + "%3A" + uri[10..];
            string workspace = Sql(JsonSerializer.Serialize(new[] { uri }));
            string multi = Sql(JsonSerializer.Serialize(new[] { uri, new Uri(other).AbsoluteUri }));
            var busy = Guid.NewGuid();
            var child = Guid.NewGuid();
            var foreignTree = Guid.NewGuid();
            var killedTree = Guid.NewGuid();
            var standalone = Guid.NewGuid();
            Execute(agy, $"""
                CREATE TABLE conversation_summaries(conversation_id, parent_conversation_id DEFAULT '',
                    spawner_conversation_id DEFAULT '', source DEFAULT 'antigravity-cli', project_id DEFAULT '',
                    workspace_uris, last_modified_time DEFAULT '{date:O}', app_data_dir DEFAULT 'antigravity-cli',
                    status DEFAULT 'CASCADE_RUN_STATUS_IDLE', killed DEFAULT 0, not_fully_idle DEFAULT 0,
                    has_waiting_steps DEFAULT 0, title, preview, raw_summary);
                INSERT INTO conversation_summaries(conversation_id, workspace_uris, source, project_id, title, preview, raw_summary)
                    VALUES ('{standalone}', {workspace}, '', 'default-cli-project', 'Example', 'private', 'private');
                INSERT INTO conversation_summaries(conversation_id, workspace_uris, parent_conversation_id, status) VALUES
                    ('{busy}', {workspace}, '', 'CASCADE_RUN_STATUS_IDLE'),
                    ('{child}', {workspace}, '{busy}', 'CASCADE_RUN_STATUS_IDLE'),
                    ('{Guid.NewGuid()}', {workspace}, '{child}', 'CASCADE_RUN_STATUS_RUNNING');
                INSERT INTO conversation_summaries(conversation_id, workspace_uris, spawner_conversation_id, killed) VALUES
                    ('{foreignTree}', {workspace}, '', 0), ('{Guid.NewGuid()}', {multi}, '{foreignTree}', 0),
                    ('{killedTree}', {workspace}, '', 0), ('{Guid.NewGuid()}', {workspace}, '{killedTree}', 1),
                    ('{Guid.NewGuid()}', {multi}, '', 0), ('{Guid.NewGuid()}', '[bad', '', 0);
                INSERT INTO conversation_summaries(conversation_id, workspace_uris, app_data_dir)
                    VALUES ('{Guid.NewGuid()}', {workspace}, 'antigravity');
                """);
            before = File.ReadAllBytes(agy);
            var agyRows = Agy();
            Check(agyRows.Length == 2 &&
                agyRows.Contains(new(standalone, "antigravity-cli", date, "Example", false, null, null, null)) &&
                agyRows.Contains(new(busy, "antigravity-cli", date, null, true, null, null, null)),
                "AGY CLI scope, URI, busy propagation or killed child");
            Check(WorkspaceIndexReader.ReadConversations(agy, WorkspaceIndexKind.AntigravityApp, root, default).Length == 0,
                "Antigravity App accepted as CLI");
            Check(before.SequenceEqual(File.ReadAllBytes(agy)), "Conversation summaries changed");
            Execute(agy, "UPDATE conversation_summaries SET status='CASCADE_RUN_STATUS_IDLE';");
            Check(Agy().All(row => !row.IsBusy) && Agy().Length == 2, "Busy did not clear");
            Execute(agy, $"UPDATE conversation_summaries SET not_fully_idle=1 WHERE conversation_id='{child}';");
            Check(Agy().Single(row => row.Id == busy).IsBusy, "Partial idle child ignored");
            Execute(agy, $"UPDATE conversation_summaries SET spawner_conversation_id='{standalone}' WHERE conversation_id='{child}';");
            Check(Agy().Length == 0, "Conflicting parent graph accepted");
            try
            {
                WorkspaceIndexReader.ReadConversations(codex, WorkspaceIndexKind.Codex, root, new CancellationToken(true));
                throw new Exception("Cancelled history read ran");
            }
            catch (OperationCanceledException) { }
            Console.WriteLine("PASS external conversation metadata, folder boundaries, ownership fields, active trees and WAL");
        }
        finally { dir.Delete(recursive: true); }
    }
}
