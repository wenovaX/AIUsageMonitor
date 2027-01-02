using System.Text;
using System.Text.Json;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using static WorkspaceIndexReaderTests;

internal static class ContextHistoryTests
{
    private static async Task Reject<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new InvalidOperationException("A stale or invalid context operation was accepted");
    }

    private static void History(string database, Guid thread, Guid revision, long bytes)
    {
        var sql = new StringBuilder($"""
            CREATE TABLE thread_turns(thread_id TEXT, turn_id TEXT, rollout_ordinal INTEGER, status TEXT,
                error_json TEXT, first_user_item_id TEXT, final_agent_item_id TEXT);
            CREATE TABLE thread_items(thread_id TEXT, turn_id TEXT, item_id TEXT, rollout_ordinal INTEGER,
                item_json TEXT, item_type TEXT);
            CREATE TABLE thread_history_projection_state(thread_id TEXT, items_revision TEXT,
                items_revision_byte_offset INTEGER, next_rollout_byte_offset INTEGER);
            INSERT INTO thread_history_projection_state VALUES ('{thread:D}', '{revision:N}', {bytes}, {bytes});
            """);
        void Turn(Guid owner, Guid turn, int ordinal, string question, string answer, int notes = 0)
        {
            var first = Guid.NewGuid();
            var last = Guid.NewGuid();
            sql.AppendLine($"INSERT INTO thread_turns VALUES ('{owner:D}', '{turn:D}', {ordinal}, 'completed', NULL, '{first:D}', '{last:D}');");
            void Item(Guid id, string type, int offset, object item)
            {
                var json = Sql(JsonSerializer.Serialize(item));
                sql.AppendLine($"INSERT INTO thread_items VALUES ('{owner:D}', '{turn:D}', '{id:D}', {ordinal + offset}, {json}, '{type}');");
            }
            // Deliberately store out of order. One turn spans two SQLite-backed item pages.
            Item(last, "agentMessage", notes + 2, new { id = last, type = "agentMessage", text = answer, phase = "final_answer" });
            for (int i = 0; i < notes; ++i)
            {
                var id = Guid.NewGuid();
                Item(id, "agentMessage", i + 2, new { id, type = "agentMessage", text = "not an answer", phase = "commentary" });
            }
            Item(first, "userMessage", 1, new { id = first, type = "userMessage", content = new[] { new { type = "text", text = question } } });
        }
        var shared = Guid.NewGuid();
        Turn(thread, shared, 20, "둘째", "Second answer", notes: 34);
        Turn(Guid.NewGuid(), shared, 20, "wrong thread", "not selected");
        Turn(thread, Guid.NewGuid(), 1, "First question", "첫 답변");
        Execute(database, sql.ToString());
    }

    private static void VerifyBatch(CodexContextBatch batch)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer)) batch.WriteParameters(writer, Guid.NewGuid());
        using var document = JsonDocument.Parse(buffer.ToArray());
        var items = document.RootElement.GetProperty("items").EnumerateArray().Select(item =>
            (item.GetProperty("role").GetString(), item.GetProperty("content")[0].GetProperty("text").GetString()));
        WorkspaceIndexReaderTests.Check(batch.Count == 2 && items.SequenceEqual([
            ("user", "First question"), ("assistant", "첫 답변"), ("user", "둘째"), ("assistant", "Second answer")
        ]), "History included another thread, commentary, a missing page or the wrong order");
    }

    internal static async Task RunAsync(ExternalConversationTerminal terminal, string home, string project,
        CodexRegistration member, Action<string, string, string> login)
    {
        var thread = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        string codex = Path.Combine(home, ".codex");
        string database = Directory.CreateDirectory(Path.Combine(home, "sql")).FullName;
        string sessions = Directory.CreateDirectory(Path.Combine(codex, "sessions")).FullName;
        string rollout = Path.Combine(sessions, $"rollout-2026-01-01T00-00-00-{thread:D}.jsonl");
        string source = Path.Combine(codex, "auth.json");
        string managed = Path.Combine(Directory.CreateDirectory(LocalAppData.ProfileDirectory(member.Profile)).FullName, "auth.json");
        string state = Path.Combine(database, "state_5.sqlite");
        string history = Path.Combine(database, "thread_history_1.sqlite");
        login(source, "other", "different");
        login(managed, "writer", "workspace");
        File.WriteAllText(rollout, "합성 데이터 · no message bodies here\n");
        long bytes = new FileInfo(rollout).Length;
        Execute(state, $"""
            CREATE TABLE threads(id TEXT, archived INTEGER, source TEXT, cwd TEXT, rollout_path TEXT,
                updated_at INTEGER, name TEXT, creator_user_id TEXT, creator_account_id TEXT, history_mode TEXT);
            INSERT INTO threads VALUES ('{thread:D}',0,'cli',{Sql(project)},{Sql(rollout)},1234,
                'Masked fixture','writer','workspace','paginated');
            """);
        var registered = member;
        var session = new ExternalConversationSession(terminal, _ => Task.FromResult<CodexRegistration[]?>([registered]));
        async Task<ExternalConversationRow> Scan() => (await session.ListAsync(project, default)).Single();
        static Task Current() => Task.CompletedTask;
        WorkspaceIndexReaderTests.Check(!(await Scan()).CanTransfer && !File.Exists(history), "A missing history database was created or authorized");
        History(history, thread, revision, bytes);
        var row = await Scan();
        WorkspaceIndexReaderTests.Check(row is { CanTransfer: true, CanResume: false, Title: null, RegisteredNickname: "Studio" },
            "Expected a masked transfer to the matched profile only");
        var target = session.ContextTarget(projectId, row);
        WorkspaceIndexReaderTests.Check(target.IsCandidate && target.Project == projectId && target.Profile == member.Profile &&
            target.LocalAccount == member.LocalAccount, "Transfer resolved the wrong registration");
        foreach (var forged in new[]
        {
            row with { BindingId = Guid.NewGuid() },
            row with { Key = row.Key with { Id = Guid.NewGuid() } },
            row with { Key = row.Key with { Source = ExternalConversationSource.CodexAppOrIde } },
            row with { UpdatedAt = row.UpdatedAt.AddMilliseconds(1) },
            row with { Title = "Unmasked" },
            row with { RegisteredNickname = "Other" },
            row with { ContextAvailable = false }
        })
            await Reject<InvalidDataException>(() => Task.FromResult(session.ContextTarget(projectId, forged)));
        await Reject<InvalidDataException>(() => session.ResumeAsync(project, row, Current, default));

        async Task Reserve(CancellationToken token, Func<Task>? current = null)
        {
            using var lease = await session.ReserveContextAsync(project, target, current ?? Current, token);
        }
        using (ExternalConversationTerminal.Reserve(thread))
            await Reject<TerminalBusyException>(() => Reserve(default));
        var profileHome = Path.GetDirectoryName(managed)!;
        using (WindowsCliTerminal.Reserve(profileHome))
        {
            WorkspaceIndexReaderTests.Check((await Scan()).IsBusy, "Active profile remained selectable");
            await Reject<TerminalBusyException>(() => Reserve(default));
        }
        var lockRoot = Directory.CreateDirectory(Path.Combine(codex, "thread-writer-locks"));
        var lockPath = Path.Combine(lockRoot.FullName, $"{thread:D}.lock");
        using (File.Open(lockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            WorkspaceIndexReaderTests.Check((await Scan()).IsBusy, "Active Codex writer remained selectable");
            await Reject<InvalidDataException>(() => Reserve(default));
        }
        WorkspaceIndexReaderTests.Check((await Scan()) == row, "An unlocked writer marker was treated as a live writer");
        var config = Path.Combine(profileHome, "config.toml");
        try
        {
            File.WriteAllText(config, "sqlite_home = 'alternate'");
            await Reject<InvalidDataException>(() => Reserve(default));
            File.WriteAllText(config, "\"sqlit\\u0065_home\" = 'alternate'");
            await Reject<InvalidDataException>(() => Reserve(default));
            File.WriteAllText(config, "# sqlite_home = 'alternate'\nmodel = 'fixture'");
            await Reserve(default);
        }
        finally { File.Delete(config); }
        using (var dismissed = new CancellationTokenSource())
        {
            await Reject<OperationCanceledException>(() => Reserve(dismissed.Token, () =>
            {
                dismissed.Cancel();
                return Task.CompletedTask;
            }));
            WorkspaceIndexReaderTests.Check(!ExternalConversationTerminal.IsBusy(thread),
                "Dismissal during reservation retained the source lease");
        }
        var original = new[] { source, managed, state, history, rollout }.ToDictionary(path => path, File.ReadAllBytes);
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            await Reject<OperationCanceledException>(() => Reserve(canceled.Token));
            using var lease = await session.ReserveContextAsync(project, target, Current, default);
            await Reject<OperationCanceledException>(() => lease.CheckAsync(canceled.Token));
            await Reject<OperationCanceledException>(() => Task.FromResult(lease.Read(canceled.Token)));
        }
        using (var lease = await session.ReserveContextAsync(project, target, Current, default))
        {
            WorkspaceIndexReaderTests.Check(ExternalConversationTerminal.IsBusy(thread), "Context read did not reserve the original conversation");
            await lease.CheckAsync(default);
            VerifyBatch(lease.Read(default));
            await lease.CheckAsync(default, launching: true);
        }
        WorkspaceIndexReaderTests.Check(!ExternalConversationTerminal.IsBusy(thread) && original.All(file =>
            file.Value.SequenceEqual(File.ReadAllBytes(file.Key))), "Source lease retained or original data changed");

        using (var lease = await session.ReserveContextAsync(project, target, Current, default))
        {
            VerifyBatch(lease.Read(default));
            Execute(history, $"UPDATE thread_history_projection_state SET items_revision='{Guid.NewGuid():N}'");
            await Reject<InvalidDataException>(() => lease.CheckAsync(default));
        }
        Execute(history, $"UPDATE thread_history_projection_state SET items_revision='{revision:N}'");
        using (var lease = await session.ReserveContextAsync(project, target, Current, default))
        {
            Execute(state, "UPDATE threads SET creator_user_id='replacement'");
            await Reject<InvalidDataException>(() => lease.CheckAsync(default, launching: true));
        }
        Execute(state, "UPDATE threads SET creator_user_id='writer'");
        registered = member with { LocalAccount = Guid.NewGuid() };
        await Reject<InvalidDataException>(() => Reserve(default));
        registered = member;
        Execute(history, $"UPDATE thread_history_projection_state SET next_rollout_byte_offset={bytes + 1}");
        WorkspaceIndexReaderTests.Check(!(await Scan()).CanTransfer, "An incomplete projection remained selectable");
        Execute(history, $"UPDATE thread_history_projection_state SET next_rollout_byte_offset={bytes}");
        var recovered = session.ContextTarget(projectId, await Scan());
        using (var lease = await session.ReserveContextAsync(project, recovered, Current, default))
            VerifyBatch(lease.Read(default));
        WorkspaceIndexReaderTests.Check(!ExternalConversationTerminal.IsBusy(thread), "Rejected context operation retained the source lease");
        Console.WriteLine("PASS synthetic context history, pagination, source preservation, cancellation, ownership, revision and recovery");
        await ContextChannelTests.RunAsync(session, recovered, project, member.Email, source, managed, state, history, rollout);
    }
}
