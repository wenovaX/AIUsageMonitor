using System.Buffers.Text;
using System.Text.Json;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using static WorkspaceIndexReaderTests;

internal static class ExternalResumeTests
{
    private const string HomeVar = "AIDECK_TEST_EXTERNAL_HOME";
    private const string CodexId = "10000000-0000-4000-8000-000000000001";
    private const string AgyId = "10000000-0000-4000-8000-000000000002";

    // Replace only discovery and the signed binary with this isolated test executable.
    private sealed class Fixture(string home, string executable) : ExternalConversationTerminal
    {
        internal override WorkspaceDiscovery Discover() => new(home, null, Path.Combine(home, "sql"), null, null);
        internal override string FindExecutable(CliTool tool) => executable;
        internal override IDisposable LockImage(WorkspaceIndexKind kind, string path) =>
            path == Environment.ProcessPath ? File.OpenRead(path) : throw new InvalidDataException();
    }

    internal static async Task<int> ChildAsync(string[] args)
    {
        string? Env(string key) => Environment.GetEnvironmentVariable(key);
        var home = Env(HomeVar)!;
        var cwd = Directory.GetCurrentDirectory();
        if (new[] { "GEMINI_API_KEY", "OPENAI_API_KEY", "CODEX_API_KEY", "GOOGLE_API_KEY",
            "CODEX_ACCESS_TOKEN", "GOOGLE_APPLICATION_CREDENTIALS", "AGY_ADC_AUTH", "CODEX_REMOTE",
            "GOOGLE_OAUTH_ACCESS_TOKEN", "AGY_CLI_FORCE_FILE_TOKEN_STORAGE" }.Any(k => Env(k) != null)) return 51;
        if (args is ["--no-daemon", "-c", "cli_auth_credentials_store=file", "resume", CodexId])
        {
            if (Env("CODEX_HOME") != Path.Combine(home, ".codex") ||
                Env("CODEX_SQLITE_HOME") != Path.Combine(home, "sql")) return 52;
        }
        else
        {
            if (Env("HOME") != home || Env("CODEX_HOME") != null || Env("CODEX_SQLITE_HOME") != null) return 53;
            if (args is ["login", "--status"] && cwd == home)
            {
                Console.WriteLine("Signed in as fixture@example.invalid (Google OAuth).");
                return 0;
            }
            if (args is ["conversations", "list", "--limit", "0"] && cwd == home)
            {
                Console.WriteLine($"{AgyId} 12.5 KiB 2026-01-23 10:34 idle Example");
                return 0;
            }
            if (args is not ["--no-server", "--conversation", AgyId]) return 54;
        }
        if (cwd != Env("AIDECK_TEST_PROJECT") || Console.IsInputRedirected) return 55;
        File.WriteAllText("resume-ready", args[^1]);
        for (int i = 0; i < 400 && !File.Exists("resume-exit"); i++) await Task.Delay(25);
        return File.Exists("resume-exit") ? 0 : 56;
    }

    private static async Task Reject<T>(Func<Task> run) where T : Exception
    {
        try { await run(); }
        catch (T) { return; }
        throw new Exception("External resume accepted a stale or busy selection");
    }

    internal static async Task RunAsync(string executable, string fixture, string project)
    {
        var home = Directory.CreateDirectory(Path.Combine(fixture, "external")).FullName;
        var codex = Path.Combine(home, ".codex");
        var rollout = Path.Combine(Directory.CreateDirectory(Path.Combine(codex, "sessions")).FullName,
            $"rollout-2026-01-01T00-00-00-{CodexId}_{AgyId}.jsonl");
        var db = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "sql")).FullName, "state_5.sqlite");
        var agy = Path.Combine(Directory.CreateDirectory(Path.Combine(home, ".gemini", "antigravity-cli")).FullName,
            "conversation_summaries.db");
        var auth = Path.Combine(codex, "auth.json");
        var ready = Path.Combine(project, "resume-ready");
        var done = Path.Combine(project, "resume-exit");
        const string email = "fixture@example.invalid";
        void Login(string user, string? apiKey = null, string? file = null, string account = "a")
        {
            var claims = new Dictionary<string, object> {
                ["email"] = email,
                ["https://api.openai.com/auth"] = new { chatgpt_account_id = account, chatgpt_user_id = user }
            };
            var jwt = "x." + Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claims)) + ".x";
            File.WriteAllText(file ?? auth, JsonSerializer.Serialize(new { auth_mode = "chatgpt", OPENAI_API_KEY = apiKey,
                tokens = new { account_id = account, id_token = jwt } }));
        }
        Login("u");
        File.WriteAllText(rollout, "do not read, copy or rewrite this conversation");
        Execute(db, $"""
            CREATE TABLE threads(id TEXT, archived INTEGER, source TEXT, cwd TEXT, rollout_path TEXT,
                updated_at INTEGER, name TEXT, creator_user_id TEXT, creator_account_id TEXT);
            INSERT INTO threads VALUES ('{CodexId}',0,'vscode',{Sql(project)},{Sql(rollout)},1234,'Shared title','u','a');
            """);
        string uris = Sql(JsonSerializer.Serialize(new[] { new Uri(project).AbsoluteUri }));
        Execute(agy, $"""
            CREATE TABLE conversation_summaries(conversation_id TEXT, parent_conversation_id TEXT,
                spawner_conversation_id TEXT, source TEXT, project_id TEXT, workspace_uris TEXT,
                last_modified_time TEXT, app_data_dir TEXT, status TEXT, title TEXT);
            INSERT INTO conversation_summaries VALUES ('{AgyId}',NULL,NULL,'antigravity-cli',NULL,
                {uris},'2026-01-01T00:00:00Z','antigravity-cli','CASCADE_RUN_STATUS_IDLE','Shared title');
            INSERT INTO conversation_summaries SELECT '10000000-0000-4000-8000-000000000003',NULL,NULL,source,
                project_id,workspace_uris,last_modified_time,app_data_dir,status,'Not in CLI' FROM conversation_summaries;
            """);
        Environment.SetEnvironmentVariable(HomeVar, home);
        Environment.SetEnvironmentVariable("AIDECK_TEST_PROJECT", project);
        try
        {
            var member = new CodexRegistration(Guid.NewGuid(), Guid.NewGuid(), "Atlas", email);
            var alternate = member with { Profile = Guid.NewGuid(), LocalAccount = Guid.NewGuid() };
            string Managed(CodexRegistration item) =>
                Path.Combine(Directory.CreateDirectory(LocalAppData.ProfileDirectory(item.Profile)).FullName, "auth.json");
            var managed = Managed(member);
            var other = Managed(alternate);
            Login("u", file: managed);
            Login("u", file: other);
            CodexRegistration[]? registered = [member];
            int scans = 0;
            var picker = new ExternalConversationSession(new Fixture(home, executable), token =>
            {
                token.ThrowIfCancellationRequested();
                scans++;
                return Task.FromResult<CodexRegistration[]?>(registered);
            });
            var rows = await picker.ListAsync(project, default);
            WorkspaceIndexReaderTests.Check(rows.Length == 2 && rows.All(row => row.CanResume && row.Title == "Shared title"),
                "Expected two distinct resumable external conversations");
            var first = rows.Single(row => row.Key.Source == ExternalConversationSource.CodexAppOrIde);
            var second = rows.Single(row => row.Key.Source == ExternalConversationSource.AntigravityCli);
            WorkspaceIndexReaderTests.Check(scans == 1 && first is { MatchState: CodexMatchState.Matched, RegisteredNickname: "Atlas" }
                && first.BindingId != Guid.Empty && second.MatchState == null && second.BindingId == Guid.Empty,
                "Codex matching changed the agy route or failed to identify the author");
            var index = new WorkspaceIndexLocation(db, WorkspaceIndexKind.Codex, codex);
            var entry = WorkspaceIndexReader.ReadConversations(db, index.Kind, project, default).Single();
            var state = new ExternalState(ExternalLogin.Codex(codex), null);
            WorkspaceIndexReaderTests.Check(
                ExternalConversationSession.RolloutNameMatches($"rollout-date-{CodexId}.jsonl", entry.Id) &&
                !ExternalConversationSession.RolloutNameMatches($"rollout-date-{AgyId}_{CodexId}.jsonl", entry.Id) &&
                !ExternalConversationSession.RolloutNameMatches($"rollout-date-{CodexId}_junk.jsonl", entry.Id),
                "Matched the wrong ID in a segmented Codex rollout name");
            ExternalConversationRow[] Map(IndexedConversation item) => ExternalConversationSession.ProjectRows(
                index, first.Key.ScopeId, state, [item], true, default);
            WorkspaceIndexReaderTests.Check(Map(entry with { CreatorAccount = null }).Length == 0 &&
                  Map(entry with { CreatorUser = null }).Length == 0 &&
                  Map(entry with { CreatorAccount = " " }).Length == 0 &&
                  Map(entry with { CreatorUser = "" }).Length == 0 &&
                  Map(entry with { Rollout = auth }).Length == 0 &&
                  Map(entry with { CreatorUser = "another", Rollout = auth }).Length == 0 &&
                  Map(entry with { CreatorUser = "another", Rollout = Path.Combine(codex, "sessions", $"rollout-absent-{CodexId}.jsonl") }).Length == 0 &&
                  Map(entry with { Id = Guid.NewGuid() }).Length == 0 &&
                  Map(entry with { Source = "cli" }).Single().Key.Source == ExternalConversationSource.CodexCli,
                "Unknown owners or invalid rollouts must never appear, even as masked rows");
            foreach (var foreign in new[] { entry with { CreatorUser = "another" }, entry with { CreatorAccount = "other" },
                         entry with { CreatorUser = "another", CreatorAccount = "other", Source = "cli" } })
            {
                WorkspaceIndexReaderTests.Check(Map(foreign).Single() is
                    { AccountMismatch: true, Title: null, IsBusy: false, CanResume: false },
                    "An idle conversation from a different user or workspace must be masked and blocked");
            }
            Task Current() => Task.CompletedTask;
            Task<TerminalRun> Open(ExternalConversationRow row) => picker.ResumeAsync(project, row, Current, default);
            async Task<ExternalConversationRow> Scan() =>
                (await picker.ListAsync(project, default)).Single(row => row.Key.Id == first.Key.Id);
            WorkspaceIndexReaderTests.Check(await Scan() == first, "An unchanged scan invalidated the selection");
            registered = [alternate];
            await Reject<InvalidDataException>(() => Open(first));
            registered = [member with { LocalAccount = alternate.LocalAccount }];
            await Reject<InvalidDataException>(() => Open(first));
            registered = [member, alternate];
            await Reject<InvalidDataException>(() => Open(first));
            registered = [member];
            Login("other", file: managed);
            await Reject<InvalidDataException>(() => Open(first));
            Login("u", file: managed);
            string moved = Path.Combine(Path.GetDirectoryName(rollout)!, $"rollout-moved-{CodexId}.jsonl");
            File.WriteAllText(moved, "unrelated fixture");
            Execute(db, $"UPDATE threads SET rollout_path={Sql(moved)}");
            await Reject<InvalidDataException>(() => Open(first));
            Execute(db, $"UPDATE threads SET rollout_path={Sql(rollout)}");
            WorkspaceIndexReaderTests.Check(!File.Exists(ready) && !ExternalConversationTerminal.IsBusy(first.Key.Id), "Rejected launch kept its lease");
            WorkspaceIndexReaderTests.Check(await Scan() == first, "Rejected launch mutated the picker");
            int roundTrips = 0;
            await Reject<InvalidDataException>(() => picker.ResumeAsync(project, first, () =>
            {
                if (++roundTrips == 2) Login("changed-during-ui-check");
                return Task.CompletedTask;
            }, default));
            Login("u");
            WorkspaceIndexReaderTests.Check(roundTrips == 2 && !File.Exists(ready) &&
                !ExternalConversationTerminal.IsBusy(first.Key.Id), "A late login change bypassed the lease check");
            var changedScan = new ExternalConversationSession(new Fixture(home, executable), _ =>
            {
                Login("changed-during-scan");
                return Task.FromResult<CodexRegistration[]?>(registered);
            });
            var remaining = await changedScan.ListAsync(project, default);
            WorkspaceIndexReaderTests.Check(remaining.Length == 1 && remaining[0].Key.Id == second.Key.Id,
                "A stale login exposed titles or hid the independent agy group");
            Login("u");
            using (var dismissed = new CancellationTokenSource())
            {
                var pending = new ExternalConversationSession(new Fixture(home, executable), _ =>
                {
                    if (ExternalConversationTerminal.IsBusy(first.Key.Id)) dismissed.Cancel();
                    return Task.FromResult<CodexRegistration[]?>(registered);
                });
                var displayed = (await pending.ListAsync(project, default)).Single(row => row.Key.Id == first.Key.Id);
                await Reject<OperationCanceledException>(() => pending.ResumeAsync(project, displayed, Current, dismissed.Token));
                WorkspaceIndexReaderTests.Check(!File.Exists(ready) && !ExternalConversationTerminal.IsBusy(first.Key.Id),
                    "Closing the picker during the profile probe left a console or a lease");
            }
            await Reject<InvalidDataException>(() => Open(first with { Key = second.Key with { Id = first.Key.Id } }));
            await Reject<InvalidDataException>(() => Open(first with { UpdatedAt = first.UpdatedAt.AddSeconds(1) }));
            await Reject<InvalidDataException>(() => picker.ResumeAsync(fixture, first, Current, default));
            await Reject<InvalidDataException>(() => picker.ResumeAsync(project, first, () =>
            {
                Login("other");
                return Task.CompletedTask;
            }, default));
            var otherPicker = new ExternalConversationSession(new Fixture(home, executable),
                _ => Task.FromResult<CodexRegistration[]?>(registered));
            async Task<ExternalConversationRow> RescanAsync() =>
                (await otherPicker.ListAsync(project, default)).Single(r => r.Key.Id == first.Key.Id);
            using (File.Open(rollout, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            {
                var busy = await RescanAsync();
                WorkspaceIndexReaderTests.Check(busy is { AccountMismatch: true, Title: null, IsBusy: true, CanResume: false },
                    "A live conversation must remain visible and masked when its original account differs");
                await Reject<InvalidDataException>(() => otherPicker.ResumeAsync(project, busy, Current, default));
            }
            var masked = await RescanAsync();
            WorkspaceIndexReaderTests.Check(masked is { AccountMismatch: true, Title: null, IsBusy: false, CanResume: false,
                MatchState: CodexMatchState.Matched, RegisteredNickname: "Atlas" },
                "Closing the writer must not grant access or expose a title");
            await Reject<InvalidDataException>(() => otherPicker.ResumeAsync(project, masked, Current, default));
            var forged = masked with { AccountMismatch = false, Title = first.Title };
            await Reject<InvalidDataException>(() => otherPicker.ResumeAsync(project, forged, Current, default));
            registered = [member with { Nickname = email }];
            WorkspaceIndexReaderTests.Check(await RescanAsync() is { RegisteredNickname: null, MatchState: CodexMatchState.Matched, CanResume: false },
                "Unsafe nickname leaked");
            registered = [];
            WorkspaceIndexReaderTests.Check(await RescanAsync() is { MatchState: CodexMatchState.NeedsConnection, CanResume: false, Title: null },
                "Expected a complete empty registry");
            foreach (CodexRegistration[]? invalid in new CodexRegistration[]?[]
            {
                null, [member, alternate], [member, member], [member with { Email = "other@example.invalid" }],
                [member, alternate with { Profile = Guid.NewGuid() }], [member with { Profile = Guid.Empty }]
            })
            {
                registered = invalid;
                WorkspaceIndexReaderTests.Check(await RescanAsync() is { MatchState: CodexMatchState.Unknown, CanResume: false,
                    RegisteredNickname: null, Title: null }, "Incomplete or ambiguous profile lookup disclosed an account");
            }
            registered = [member];
            Login("u", "mixed-auth-fixture");
            WorkspaceIndexReaderTests.Check(await RescanAsync() is { MatchState: CodexMatchState.Matched, CanResume: false, Title: null },
                "A registered account cannot substitute for an invalid original login");
            await Reject<InvalidDataException>(() => Open(first));
            Login("u");
            registered = [];
            WorkspaceIndexReaderTests.Check(await RescanAsync() is { MatchState: null, CanResume: true, Title: "Shared title" },
                "A working original login cannot require a managed profile");
            registered = [member];
            Console.WriteLine("PASS original vs registered identity, missing, ambiguity, stale bindings, masked nickname and moved rollout");
            using (File.Open(rollout, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            {
                WorkspaceIndexReaderTests.Check(Map(entry).Single().IsBusy, "Live writer was ignored");
                await Reject<InvalidDataException>(() => Open(first));
            }
            int checks = 0;
            await Reject<OperationCanceledException>(() => picker.ResumeAsync(project, first,
                () => ++checks == 2 ? throw new OperationCanceledException() : Current(), default));
            WorkspaceIndexReaderTests.Check(checks == 2 && !File.Exists(ready), "Stale selection launched a console");
            var original = new[] { auth, managed, other, rollout, moved, db, agy }.ToDictionary(f => f, File.ReadAllBytes);
            foreach (var selected in new[] { first, second })
            {
                var run = await Open(selected);
                try
                {
                    for (int i = 0; i < 250 && !File.Exists(ready) && !run.Failed.IsCompleted; i++) await Task.Delay(20);
                    WorkspaceIndexReaderTests.Check(File.Exists(ready) && File.ReadAllText(ready) == selected.Key.Id.ToString("D"),
                        "Wrong conversation, environment or working directory");
                    WorkspaceIndexReaderTests.Check(ExternalConversationTerminal.IsBusy(selected.Key.Id), "Console lost the conversation lease");
                    await Reject<TerminalBusyException>(() => Open(selected));
                }
                finally { File.WriteAllText(done, "close"); }
                WorkspaceIndexReaderTests.Check(!await run.Failed && !ExternalConversationTerminal.IsBusy(selected.Key.Id),
                    "Console failed or retained the lease");
                File.Delete(done);
                File.Delete(ready);
            }
            WorkspaceIndexReaderTests.Check(original.All(p => p.Value.SequenceEqual(File.ReadAllBytes(p.Key))), "Changed original login or session");
            Console.WriteLine("PASS external picker, source, ownership, cancellation, console, lease and preservation");
            var contextHome = Directory.CreateDirectory(Path.Combine(fixture, "context-history")).FullName;
            await ContextHistoryTests.RunAsync(new Fixture(contextHome, executable), contextHome, project,
                new CodexRegistration(Guid.NewGuid(), Guid.NewGuid(), "Studio", email),
                (path, user, account) => Login(user, file: path, account: account));
        }
        finally
        {
            Environment.SetEnvironmentVariable(HomeVar, null);
            Environment.SetEnvironmentVariable("AIDECK_TEST_PROJECT", null);
        }
    }
}
