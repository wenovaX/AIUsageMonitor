using System.Text;
using System.Text.Json;
using AIUsageMonitor.Services;
using static WorkspaceIndexReaderTests;

// Both child roles run this test executable. Neither uses a real CLI or a personal profile.
internal static class ContextChannelTests
{
    internal const string ProfileVariable = "AIDECK_TEST_CONTEXT_PROFILE";
    private const string Destination = "90000000-0000-4000-8000-000000000123";
    private static readonly string[] Methods =
        ["initialize", "initialized", "account/read", "thread/start", "account/read", "thread/inject_items"];

    private static string Trace(string home) => Path.Combine(home, "channel.trace");
    private static string Rollout(string home) =>
        Path.Combine(home, "sessions", $"rollout-2026-01-01T00-00-00-{Destination}.jsonl");

    internal static async Task<int> ChildAsync(string[] args, string profile)
    {
        string? Env(string key) => Environment.GetEnvironmentVariable(key);
        if (!Guid.TryParseExact(profile, "N", out var id) || id == Guid.Empty ||
            Env("AIDECK_TEST_PROJECT") is not { } project) return 71;
        string home = LocalAppData.CheckedProfileDirectory(id);
        if (Env("CODEX_HOME") != home || Env("CODEX_SQLITE_HOME") != home ||
            Env("CODEX_ACCESS_TOKEN") != null || Env("OPENAI_API_KEY") != null || Env("CODEX_API_KEY") != null)
            return 72;
        if (args is ["--no-daemon", "-c", "cli_auth_credentials_store=file", "resume", Destination])
        {
            if (Directory.GetCurrentDirectory() != project || Console.IsInputRedirected || !File.Exists(Rollout(home))) return 73;
            bool second = File.ReadAllLines(Trace(home)).Contains("resume");
            File.AppendAllText(Trace(home), "resume\n");
            return second ? 0 : 74; // The first terminal fails after the write has committed.
        }
        if (args is not ["--no-daemon", "app-server", "--listen", "stdio://", "-c",
            "cli_auth_credentials_store=file", "-c", "sqlite_home='.'"] ||
            Directory.GetCurrentDirectory() != home || !Console.IsInputRedirected) return 75;

        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        foreach (string method in Methods)
        {
            using var packet = JsonDocument.Parse(await Console.In.ReadLineAsync() ?? throw new InvalidDataException());
            var request = packet.RootElement;
            if (request.GetProperty("method").GetString() != method) return 76;
            File.AppendAllText(Trace(home), method + "\n");
            if (method == "initialized") continue;
            var p = request.GetProperty("params");
            object result = new { };
            switch (method)
            {
                case "initialize":
                    if (!p.GetProperty("capabilities").GetProperty("experimentalApi").GetBoolean()) return 77;
                    break;
                case "account/read":
                    if (p.GetProperty("refreshToken").GetBoolean()) return 78;
                    result = new { account = new { type = "chatgpt", email = "fixture@example.invalid" } };
                    break;
                case "thread/start":
                    if (p.GetProperty("cwd").GetString() != project || p.GetProperty("ephemeral").GetBoolean() ||
                        p.GetProperty("threadSource").GetString() != "ai_deck_context") return 79;
                    result = new { thread = new { id = Destination, cwd = project, ephemeral = false, source = "vscode",
                        threadSource = "ai_deck_context", path = Rollout(home), status = new { type = "idle" }, turns = Array.Empty<object>() } };
                    break;
                case "thread/inject_items":
                    if (p.GetProperty("threadId").GetString() != Destination) return 80;
                    Save(home, project, p.GetProperty("items"));
                    break;
            }
            await Console.Out.WriteLineAsync(JsonSerializer.Serialize(new { id = request.GetProperty("id"), result }));
        }
        return await Console.In.ReadLineAsync() == null ? 0 : 81;
    }

    private static void Save(string home, string folder, JsonElement items)
    {
        var path = Rollout(home);
        var messages = items.EnumerateArray().Select(item => (item.GetProperty("role").GetString(),
            item.GetProperty("content")[0].GetProperty("text").GetString()));
        if (!messages.SequenceEqual([("user", "First question"), ("assistant", "첫 답변"),
            ("user", "둘째"), ("assistant", "Second answer")])) throw new InvalidDataException();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write)))
        {
            writer.WriteLine(JsonSerializer.Serialize(new { type = "session_meta",
                payload = new { id = Destination, cwd = folder, thread_source = "ai_deck_context" } }));
            foreach (var item in items.EnumerateArray())
                writer.WriteLine(JsonSerializer.Serialize(new { type = "response_item", payload = item }));
        }
        Execute(Path.Combine(home, "state_5.sqlite"), $"""
            CREATE TABLE threads(id TEXT, archived INTEGER, source TEXT, cwd TEXT, rollout_path TEXT,
                updated_at INTEGER, name TEXT, creator_user_id TEXT, creator_account_id TEXT, thread_source TEXT);
            INSERT INTO threads VALUES ('{Destination}',0,'vscode',{Sql(folder)},{Sql(path)},1235,
                'Destination','writer','workspace','ai_deck_context');
            """);
    }

    internal static async Task RunAsync(ExternalConversationSession session, CodexContextTarget target,
        string folder, string email, params string[] originals)
    {
        string home = LocalAppData.CheckedProfileDirectory(target.Profile);
        var before = originals.ToDictionary(path => path, File.ReadAllBytes);
        string[] Receipts() => Directory.GetFiles(home, ".aideck-context-*");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        async Task<bool> Attempt()
        {
            // Recreate all writer-side state to exercise durable recovery.
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException();
            var cli = new CodexCliService(executable);
            var transfer = new CodexContextTransfer(target);
            TerminalRun? run = null;
            async Task<ICodexContextChannel> Reserve(CodexContextTarget intent, CancellationToken ct)
            {
                var lease = await session.ReserveContextAsync(folder, intent, () => Task.CompletedTask, ct);
                return new CodexContextChannel(intent, lease, cli, folder, email, home, launched => run = launched);
            }
            await cli.WithContextProfileAsync(target.Profile, () =>
                transfer.RunAsync((_, _) => Task.FromResult(true), Reserve, token), token);
            WorkspaceIndexReaderTests.Check(transfer.Destination == Guid.Parse(Destination) &&
                transfer.Phase == CodexContextPhase.Opened && run != null, "Context opened the wrong terminal");
            return await run!.Failed.WaitAsync(token);
        }
        Environment.SetEnvironmentVariable(ProfileVariable, target.Profile.ToString("N"));
        try
        {
            WorkspaceIndexReaderTests.Check(await Attempt(), "First synthetic terminal was expected to fail");
            var receipt = Receipts().Single();
            WorkspaceIndexReaderTests.Check(File.ReadAllBytes(receipt).SequenceEqual(Guid.Parse(Destination).ToByteArray()) &&
                File.ReadAllLines(Trace(home)).SequenceEqual(Methods.Append("resume")), "Failure lost its recovery ID");

            var saved = File.ReadAllBytes(Rollout(home));
            File.AppendAllText(Rollout(home), "{\"type\":\"response_item\",\"payload\":{}}\n");
            try
            {
                await Attempt();
                throw new InvalidOperationException("A changed destination was reopened");
            }
            catch (CodexCliException ex) when (ex.MessageKey == "external_chats.context_pending") { }
            finally { File.WriteAllBytes(Rollout(home), saved); }
            WorkspaceIndexReaderTests.Check(Receipts().Single() == receipt &&
                File.ReadAllLines(Trace(home)).SequenceEqual(Methods.Append("resume")), "Unverified recovery repeated a write or launch");
            WorkspaceIndexReaderTests.Check(!await Attempt() && Receipts().Length == 0 &&
                File.ReadAllLines(Trace(home)).SequenceEqual(Methods.Append("resume").Append("resume")) &&
                saved.SequenceEqual(File.ReadAllBytes(Rollout(home))), "Recovery must reopen only the saved thread and clear the receipt");
            WorkspaceIndexReaderTests.Check(before.All(pair => pair.Value.SequenceEqual(File.ReadAllBytes(pair.Key))) &&
                !ExternalConversationTerminal.IsBusy(target.Row.Key.Id) && !TerminalSessions.IsBusy(target.Profile),
                "Recovery changed original data or kept a source or destination lease");
            Console.WriteLine("PASS context channel, failed terminal, changed destination rejected, one start/inject, two opens and receipt cleanup");
        }
        finally { Environment.SetEnvironmentVariable(ProfileVariable, null); }
    }
}
