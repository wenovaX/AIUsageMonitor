using AIUsageMonitor.Models;
using AIUsageMonitor.Services;
using System.Text.Json;

internal static class AccountActionTests
{
    private static readonly DateTimeOffset Until = new(2099, 4, 3, 0, 0, 0, TimeSpan.Zero);

    internal static string Login(string email, string workspace = "personal", string? user = "owner", string plan = "plus")
    {
        var claims = new Dictionary<string, object>
        {
            ["email"] = email,
            ["https://api.openai.com/auth"] = new
            {
                chatgpt_account_id = workspace, chatgpt_user_id = user, chatgpt_plan_type = plan,
                chatgpt_subscription_active_until = Until
            }
        };
        string payload = System.Buffers.Text.Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claims));
        return JsonSerializer.Serialize(new { tokens = new { account_id = workspace, id_token = $"x.{payload}.x" } });
    }

    private static async Task CheckReloginAsync(CodexCliService cli, AccountActions actions, AccountOperations ops,
        CodexAccountManagerService codex, CodexAccount account, Guid profile, string path)
    {
        string home = LocalAppData.ProfileDirectory(profile);
        string auth = Path.Combine(home, "auth.json");
        string config = Path.Combine(home, "config.toml");
        string history = Path.Combine(home, "history.jsonl");
        var accountId = account.id;
        var neighbor = new CodexAccount { email = "neighbor@example.invalid" };
        codex.Accounts.Add(neighbor);
        account.name = "Existing alias";
        account.plan_type = "free";
        account.SubscriptionUntil = null;
        File.WriteAllText(auth, Login(account.email, plan: "free"));
        File.WriteAllText(config, "original");
        File.WriteAllText(history, "previous-session");
        var result = await actions.ConnectCodexAsync(ops.TryBegin()!, null, true);
        var reopened = new CodexAccountManagerService(new TokenStorageService());
        await reopened.LoadAccountsAsync();
        if (result?.Account != account || account.id != accountId || account.CliProfileId != profile ||
            account.SubscriptionUntil != Until || account.plan_type != "plus" || account.IsAnonymous ||
            !reopened.Accounts.Select(a => a.id).SequenceEqual([accountId, neighbor.id]) ||
            reopened.Accounts[0].SubscriptionUntil != Until || reopened.Accounts[0].name != "Existing alias" ||
            reopened.Accounts[0].CliProfileId != profile || File.ReadAllText(auth) != Login(account.email))
            throw new Exception("Repeated Add failed to update plan and subscription in place");

        async Task RejectAsync(string prior, string error, bool targeted)
        {
            File.WriteAllText(auth, prior);
            var rows = File.ReadAllBytes(path);
            var rejected = await actions.ConnectCodexAsync(ops.TryBegin()!, targeted ? account : null, false);
            if (rejected?.ErrorKey != error || File.ReadAllText(auth) != prior ||
                !rows.SequenceEqual(File.ReadAllBytes(path)) || account.CliProfileId != profile)
                throw new Exception("Mismatched or ambiguous login changed the existing account");
        }
        await RejectAsync(Login(account.email, "other"), "errors.codex_cli_wrong_account", false);
        await RejectAsync(Login(account.email, user: "other"), "errors.codex_cli_wrong_account", true);
        await RejectAsync(Login(account.email, user: null), "errors.codex_cli_unverified", false);
        await RejectAsync("{}", "errors.codex_cli_unverified", true);
        neighbor.email = account.email;
        await RejectAsync(Login(account.email, plan: "free"), "errors.codex_cli_unverified", false);
        neighbor.CliProfileId = profile;
        await RejectAsync(Login(account.email), "errors.codex_cli_duplicate", false);
        // The first match has the same email but a different workspace.
        var other = Guid.NewGuid();
        var otherAuth = Path.Combine(Directory.CreateDirectory(LocalAppData.ProfileDirectory(other)).FullName, "auth.json");
        var team = Login(account.email, workspace: "team");
        neighbor.CliProfileId = other;
        await RejectAsync(Login(account.email, plan: "free"), "errors.codex_cli_unverified", false);
        File.WriteAllText(otherAuth, "{}");
        await RejectAsync(Login(account.email, plan: "free"), "errors.codex_cli_unverified", false);
        File.WriteAllText(otherAuth, team);
        if ((await actions.ConnectCodexAsync(ops.TryBegin()!, neighbor, false))?.ErrorKey != "errors.codex_cli_wrong_account" ||
            File.ReadAllText(otherAuth) != team)
            throw new Exception("Explicit login into a different workspace changed the selected profile");
        codex.Accounts.Move(1, 0);
        var matched = await actions.ConnectCodexAsync(ops.TryBegin()!, null, false);
        if (matched?.Account != account || File.ReadAllText(otherAuth) != team || account.CliProfileId != profile)
            throw new Exception("Email collision replaced the wrong workspace");
        codex.Accounts.Remove(neighbor);
        await codex.SaveAccountsAsync();
        await cli.DeleteLocalProfileAsync(other);
        if (File.ReadAllText(history) != "previous-session" || File.ReadAllText(config) != "original" ||
            Directory.GetDirectories(Path.GetDirectoryName(home)!).Length != 1)
            throw new Exception("Login touched history or configuration, or left a candidate behind");
        Console.WriteLine("PASS Codex re-login, subscription reload, stable order, home and identity guards");
    }

#if WINDOWS_PROJECTS
    private static async Task CheckRecoveryAsync(CodexCliService cli, Guid home, string email)
    {
        var auth = Path.Combine(LocalAppData.ProfileDirectory(home), "auth.json");
        var prior = Login(email, plan: "free");
        File.WriteAllText(auth, prior);
        Microsoft.Win32.SafeHandles.SafeFileHandle? held = null;
        Guid staged = default;
        try
        {
            await cli.LoginAndSaveAsync(email, (profile, identity) =>
            {
                staged = profile;
                return cli.ReauthenticateAsync(home, profile, identity.Email, () =>
                {
                    // Simulate both account save failure and a sharing violation on rollback.
                    held = File.OpenHandle(Path.Combine(LocalAppData.ProfileDirectory(profile), "auth.json"),
                        FileMode.Open, FileAccess.Read, FileShare.None);
                    throw new IOException();
                }, default);
            }, default);
            throw new Exception("Failed restoration reported success");
        }
        catch (CodexLoginRecoveryException) { }
        finally { held?.Dispose(); }
        var backup = Path.Combine(LocalAppData.ProfileDirectory(staged), "auth.json");
        if (File.ReadAllText(backup) != prior || File.ReadAllText(auth) != Login(email))
            throw new Exception("Failed restoration discarded the only previous credential");
        TerminalProtection.Exchange(auth, backup);
        await cli.DeleteLocalProfileAsync(staged);
        Console.WriteLine("PASS unavailable rollback preserves the staged recovery copy");
    }
#endif

    internal sealed class TestProviders : IRefreshProviders, IRefreshNetwork
    {
        internal int Requests;
        public Task<bool> LoadAsync() => Task.FromResult(true);
        public Task StopReuseAsync() => Task.CompletedTask;
        public Task SaveAsync(AiProvider provider) => throw new NotSupportedException();
        public Func<Task<string?>>? SharedLoginProbe => null;
        public RefreshRequest Create(RefreshKey key, IRefreshableAccount account, Action<RefreshPhase, Exception?> update,
            SharedLoginBatch? batchLogin, bool reuseServer) { Requests++; throw new NotSupportedException(); }
        public void Start(Action<bool> changed) { }
        public Task CheckAsync() => Task.CompletedTask;
        public void Stop() { }
    }

    internal static async Task RunAsync(CodexCliService cli)
    {
        var tokens = new TokenStorageService();
        var google = new AccountManagerService(tokens);
        var codex = new CodexAccountManagerService(tokens);
        var projects = new ApiProjectUsageService();
        var radar = new GoogleRadarService();
        var actions = new AccountActions(google, codex, cli, tokens, radar, new(google, codex), projects)
        {
#if WINDOWS_PROJECTS
            AgyProfiles = new(AppDataPaths.DataDirectory, Environment.ProcessPath!)
#endif
        };
        var providers = new TestProviders();
        var session = new RefreshSession(new(google.Accounts, codex.Accounts, projects.Accounts), new(), providers, 1);
        var ops = session.Operations;
        await session.StartAsync(() => Task.CompletedTask, providers);
        var account = (await actions.ConnectCodexAsync(ops.TryBegin()!, null, false))?.Account as CodexAccount;
        if (account?.CliProfileId is not Guid old || codex.Accounts.Single() != account)
            throw new Exception("Missing committed profile");
        var path = AppDataPaths.GetDataFilePath("codex_accounts.json");
        await CheckReloginAsync(cli, actions, ops, codex, account, old, path);
#if WINDOWS_PROJECTS
        await CheckRecoveryAsync(cli, old, account.email);
#endif
        var original = File.ReadAllBytes(path);
        var home = LocalAppData.ProfileDirectory(old);
        var auth = Path.Combine(home, "auth.json");
        var previous = Login(account.email, plan: "free");
        File.WriteAllText(auth, previous);
        File.Delete(path);
        Directory.CreateDirectory(path);
        var failed = await actions.ConnectCodexAsync(ops.TryBegin()!, account, false);
        if (failed?.ErrorKey == null || account.CliProfileId != old || File.ReadAllText(auth) != previous)
            throw new Exception("Failed write lost the live profile");
        Directory.Delete(path);
        File.WriteAllBytes(path, original);
        var retry = await actions.ConnectCodexAsync(ops.TryBegin()!, account, false);
        var persisted = JsonFileUtility.Read<List<CodexAccount>>(path)!.Single();
        if (retry?.Account != account || account.CliProfileId != old || persisted.CliProfileId != old ||
            File.ReadAllText(auth) != Login(account.email))
            throw new Exception("Card login did not update the original home");
#if MAC_PERSONAL
        await TerminalProtectionTests.RunAsync(actions, session, codex, account, providers, path);
#elif WINDOWS_PROJECTS
        using (WindowsCliTerminal.Reserve(LocalAppData.ProfileDirectory(account.CliProfileId!.Value)))
        {
            await CheckActiveRefreshAsync(AiProvider.Codex, account);
            var relink = await actions.ConnectCodexAsync(ops.TryBegin()!, account, false);
            var duplicate = await actions.ConnectCodexAsync(ops.TryBegin()!, null, false);
            var delete = await actions.RemoveAsync(ops.TryBegin()!, AiProvider.Codex, account,
                (_, _) => throw new Exception("Removed the active Codex account alias"));
            if (relink?.ErrorKey != TerminalBusyException.MessageKey || duplicate?.ErrorKey != TerminalBusyException.MessageKey ||
                delete?.ErrorKey != TerminalBusyException.MessageKey || File.ReadAllText(auth) != Login(account.email))
                throw new Exception("Active Codex refresh allowed a login change or removal");
        }
#endif

        var target = new CloudAccount { email = "expected@example.invalid" };
        google.Accounts.Add(target);
        var mismatch = await actions.ConnectGoogleAsync(ops.TryBegin()!, target, false);
        if (mismatch?.ErrorKey != "errors.agy_mismatch" || google.Accounts.Count != 1 || target.HasGoogleLogin)
            throw new Exception("Reauthentication accepted a different Google identity");

        var a = new ApiProjectAccount { Provider = AiProvider.OpenAiApi };
        var b = new ApiProjectAccount { Provider = AiProvider.GeminiApi };
        var c = new ApiProjectAccount { Provider = AiProvider.OpenAiApi };
        projects.Accounts.AddRange([a,b,c]);
        bool removed = false;
        var blocked = AppDataPaths.GetDataFilePath("api-projects.json");
        Directory.CreateDirectory(blocked);
        var deletion = await actions.RemoveAsync(ops.TryBegin()!, b.Provider, b, (_, _) => { removed = true; return Task.CompletedTask; });
        if (deletion?.ErrorKey != "api_projects.save_error" || removed || !projects.Accounts.SequenceEqual([a,b,c]))
            throw new Exception("API save failure lost order or alias");
        try { await projects.CommitAsync(a, "replacement"); throw new Exception("Ignored failed API replacement"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (a.ProtectedCredential != "") throw new Exception("Published uncommitted credential");
        Directory.Delete(blocked);
        deletion = await actions.RemoveAsync(ops.TryBegin()!, b.Provider, b, (_, _) => { removed = true; return Task.CompletedTask; });
        var records = JsonFileUtility.Read<ApiProjectAccount[]>(blocked)!;
        if (deletion is not { ErrorKey: null } || !removed || !records.Select(x => x.id).SequenceEqual([a.id,c.id]))
            throw new Exception("API retry changed neighboring accounts");
#if WINDOWS_PROJECTS
        await CheckOpenAiKeyAsync(projects, actions, ops);
        await CheckTerminalExitDuringOutageAsync();
        await CheckApiProfileAsync(actions, ops, projects, AiProvider.GeminiApi);
        await CheckApiProfileAsync(actions, ops, projects, AiProvider.OpenAiApi);
        await ApiIdentityTests.RunAsync();
#endif

        var reservation = ops.TryBegin()!;
        if (ops.TryBegin() != null) throw new Exception("Conflicting prompt accepted");
        var replacement = new CloudAccount { id = target.id };
        google.Accounts[0] = replacement;
        var stale = await actions.RemoveAsync(reservation, AiProvider.Antigravity, target, (_, _) => Task.CompletedTask);
        if (stale?.ErrorKey == null || google.Accounts.Single() != replacement)
            throw new Exception("Stale removal reached the replacement account");

        var import = AppDataPaths.GetDataFilePath("sample.json");
        File.WriteAllText(import, "{");
        if ((await actions.ImportAsync(ops.TryBegin()!, AiProvider.Codex, import))?.ErrorKey == null ||
            codex.Accounts.Single() != account)
            throw new Exception("Malformed import accepted");
        File.WriteAllText(import, actions.Export(AiProvider.Codex));
        if (await actions.ImportAsync(ops.TryBegin()!, AiProvider.Codex, import) is not { ErrorKey: null } ||
            codex.Accounts.Single().CliProfileId != account.CliProfileId)
            throw new Exception("Reimport changed profile ownership");
#if WINDOWS_PROJECTS
        await CheckGoogleThenAgyAsync(actions, ops, tokens);
#endif
        var pending = ops.TryBegin()!;
        await session.StopAsync(() => Task.CompletedTask, () => Task.CompletedTask);
        if (pending.Ready || ops.TryBegin() != null ||
            await actions.RemoveAsync(pending, AiProvider.Codex, account, (_, _) => Task.CompletedTask) != null ||
            codex.Accounts.Single() != account)
            throw new Exception("Accepted confirmation after shutdown");
        await ObservedProviderTests.RunAsync(actions);
        Console.WriteLine("PASS Google mismatch, stale prompts, import, API order and alias rollback");
        Console.WriteLine("PASS account operations, repeated login, save rollback and profile retention");
    }
#if WINDOWS_PROJECTS
    private static async Task CheckTerminalExitDuringOutageAsync()
    {
        var queue = new RefreshCoordinator(1);
        var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var key = new RefreshKey(AiProvider.Codex, "fixture");
        int calls = 0;
        var active = queue.Enqueue(new(key, async _ =>
        {
            if (++calls != 1) return;
            began.SetResult();
            await finish.Task;
            throw new HttpRequestException();
        }, 1, TimeSpan.FromSeconds(5), (_, _) => { }), RefreshPriority.Manual);
        await began.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var watcher = queue.WaitForRunningAsync(key);
        queue.SetOffline(true);
        queue.SetOffline(false);
        finish.SetResult();
        await active.WaitAsync(TimeSpan.FromSeconds(5));
        if (!await watcher || calls != 2)
            throw new Exception("Reconnect after terminal exit must satisfy the pending full refresh");
        await queue.StopAsync();
        Console.WriteLine("PASS terminal exit during outage joins requeued full refresh");
    }

    private static async Task CheckOpenAiKeyAsync(ApiProjectUsageService projects, AccountActions actions, AccountOperations ops)
    {
        foreach (string payload in new[] { "{}", """{"data":null}""", """{"data":[{}]}""",
                     """{"data":[{"results":[null]}]}""" })
        {
            using var invalid = System.Text.Json.JsonDocument.Parse(payload);
            try
            {
                _ = ApiProjectUsageService.ParseOpenAiBuckets(invalid.RootElement).ToArray();
                throw new Exception("Invalid response would allow Admin key replacement");
            }
            catch (InvalidDataException) { }
        }
        using (var empty = System.Text.Json.JsonDocument.Parse("""{"data":[{"results":[]}]}"""))
            if (ApiProjectUsageService.ParseOpenAiBuckets(empty.RootElement).Any())
                throw new Exception("Empty billing period must contain no results");
        const string sample = "sk-proj-test";
        var admin = new ApiProjectAccount { Provider = AiProvider.OpenAiApi, ProjectId = "proj_test" };
        var key = new ApiProjectAccount { Provider = AiProvider.OpenAiApi,
            OpenAiKeyFingerprint = ApiProjectUsageService.FingerprintOpenAiKey(sample) };
        if (admin.IsOpenAiKey || admin.TerminalOwner != null ||
            ApiProjectUsageService.IsValidOpenAiProjectId("") ||
            ApiProjectUsageService.IsValidOpenAiKey("sk-admin-test") ||
            ApiProjectUsageService.IsValidOpenAiKey("sk-ADMIN-test") ||
            ApiProjectUsageService.IsValidOpenAiKey("sk-bad\r\nheader") ||
            ApiProjectUsageService.IsValidOpenAiKey("not-an-api-key") ||
            !ApiProjectUsageService.MatchesOpenAiKey(key, sample) ||
            ApiProjectUsageService.MatchesOpenAiKey(key, sample + "other") ||
            ApiProjectUsageService.MatchesOpenAiKey(admin, sample))
            throw new Exception("Invalid OpenAI key or project classification");
        using var json = System.Text.Json.JsonDocument.Parse("""{"data":[{"id":"b"},{"id":"a"},{"id":"b"}]}""");
        key.Snapshot = ApiProjectUsageService.ParseOpenAiModels(json.RootElement);
        if (key.Snapshot is not { OpenAiModels: ["a", "b"], Cost: null, Requests: null, GeminiModels: null })
            throw new Exception("Model listing incorrectly exposed billing or usage");
        try
        {
            ApiProjectUsageService.ParseOpenAiModels(default);
            throw new Exception("Accepted invalid model response");
        }
        catch (InvalidDataException) { }
        var second = new ApiProjectAccount { Provider = AiProvider.OpenAiApi,
            OpenAiKeyFingerprint = ApiProjectUsageService.FingerprintOpenAiKey(sample + "other") };
        await projects.CommitAsync(admin, "protected-admin");
        var file = AppDataPaths.GetDataFilePath(ApiProjectUsageService.FileName);
        var before = File.ReadAllBytes(file);
        foreach (var (provider, project, wrong, regular) in new[]
        {
            (AiProvider.OpenAiApi, "proj_test", sample, false),
            (AiProvider.OpenAiApi, "proj_test", "AQ.fixture", false),
            (AiProvider.OpenAiApi, "", "sk-admin-test", true),
            (AiProvider.GeminiApi, "", sample, false),
            (AiProvider.GeminiApi, "", "sk-admin-fixture", false),
            (AiProvider.GeminiApi, "", "unknown", false)
        })
        {
            var rejected = await actions.ConnectProjectAsync(ops.TryBegin()!, provider, project, wrong, regular);
            if (rejected?.ErrorKey != "api_projects.key_mismatch" || rejected.Account != null ||
                admin.ProtectedCredential != "protected-admin" || !before.SequenceEqual(File.ReadAllBytes(file)))
                throw new Exception("Invalid provider or key type reached storage or initial refresh");
        }
        Console.WriteLine("PASS cross-provider API credentials rejected before encryption, replacement or refresh");
        foreach (var value in new[] { "AQ.fixture", "AIzaFixture", sample, "sk-admin-fixture", "other" })
        {
            var gemini = new ApiProjectAccount { Provider = AiProvider.GeminiApi,
                GeminiKeyFingerprint = ApiProjectUsageService.FingerprintGeminiKey(value) };
            if (ApiProjectUsageService.MatchesKey(gemini, value) != (value is "AQ.fixture" or "AIzaFixture") ||
                ApiProjectUsageService.MatchesKey(gemini, value + "changed") ||
                ApiProjectUsageService.MatchesKey(admin, value) != (value == "sk-admin-fixture") ||
                ApiProjectUsageService.MatchesKey(key, value) != (value == sample))
                throw new Exception("Unprotected API key accepted for wrong provider, purpose or fingerprint");
        }
        await projects.CommitAsync(key, "protected-1");
        await projects.CommitAsync(second, "protected-2");
        var copy = new ApiProjectUsageService();
        await copy.LoadAsync();
        if (copy.Accounts.Count(a => a.IsOpenAiKey) != 2 ||
            copy.Accounts.Single(a => a.id == admin.id).IsOpenAiKey ||
            copy.Accounts.Single(a => a.id == key.id).Snapshot?.OpenAiModels is not ["a", "b"] ||
            !ApiProjectUsageService.MatchesOpenAiKey(copy.Accounts.Single(a => a.id == key.id), sample))
            throw new Exception("OpenAI key list merged credentials or lost the model snapshot");
        await projects.CommitAsync(second, null);
        await projects.CommitAsync(key, null);
        await projects.CommitAsync(admin, null);
        Console.WriteLine("PASS OpenAI API key classification, distinct storage and model list");
    }

    private static async Task CheckApiProfileAsync(AccountActions actions, AccountOperations ops,
        ApiProjectUsageService projects, AiProvider provider)
    {
        var row = new ApiProjectAccount
        {
            Provider = provider,
            GeminiKeyFingerprint = provider == AiProvider.GeminiApi ? new string('A', 64) : null,
            OpenAiKeyFingerprint = provider == AiProvider.OpenAiApi ? new string('B', 64) : null
        };
        await projects.CommitAsync(row, "original");
        var owner = row.TerminalOwner ?? throw new Exception("Missing API owner");
        var other = owner with { Provider = row.IsOpenAiKey ? AiProvider.Codex : AiProvider.Antigravity };
        var home = Directory.CreateDirectory(row.IsOpenAiKey ? OpenAiTerminal.Home(owner.AccountId)
            : GeminiTerminal.Home(owner.AccountId)).FullName;
        var damaged = new ApiProjectAccount { Provider = provider, id = row.id,
            OpenAiKeyFingerprint = row.OpenAiKeyFingerprint?[..5],
            GeminiKeyFingerprint = row.GeminiKeyFingerprint?[..5] };
        if (damaged.TerminalOwner != owner ||
            !TerminalProtection.Profile.Capture(damaged).HasHistory())
            throw new Exception("Damaged key would skip the conversation deletion warning");
        var store = new ProjectStore();
        Guid project = default;
        await store.UpdateAsync(c =>
        {
            project = c.Add("API fixture", null, []).Id;
            c.RecordLaunch(project, owner, null);
            c.RecordLaunch(project, other, null);
        });
        int removed = 0;
        Task RemoveAlias(AiProvider provider, string id)
        {
            if (provider == row.Provider && id == row.id) removed++;
            return Task.CompletedTask;
        }
        Task<AccountResult?> Delete() => actions.RemoveAsync(ops.TryBegin()!, row.Provider, row, RemoveAlias);
        using (WindowsCliTerminal.Reserve(home))
        {
            await CheckActiveRefreshAsync(provider, row);
            try { await projects.CommitAsync(row, "blocked"); throw new Exception("Changed a live API key"); }
            catch (TerminalBusyException) { }
            if ((await Delete())?.ErrorKey != TerminalBusyException.MessageKey)
                throw new Exception("Removed a live API key");
        }
        var path = AppDataPaths.GetDataFilePath(ApiProjectUsageService.FileName);
        using (File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            if ((await Delete())?.ErrorKey != "api_projects.save_error")
                throw new Exception("API removal ignored a failed account-list write");
        }
        await actions.RetryCleanupAsync(RemoveAlias);
        if (row.ProtectedCredential != "original" || !projects.Accounts.Contains(row) || removed != 0)
            throw new Exception("Failed removal or replacement modified API account");
        await projects.CommitAsync(row, "replacement");
        if (row.ProtectedCredential != "replacement" || !Directory.Exists(home) ||
            (await store.ReadAsync()).HistoryFor(project, owner) == null)
            throw new Exception("Replacement discarded the API profile");
        if (await Delete() is not { ErrorKey: null } || removed != 1 || Directory.Exists(home) ||
            projects.Accounts.Contains(row))
            throw new Exception("Confirmed API cleanup failed");
        var retained = await store.ReadAsync();
        if (retained.HistoryFor(project, owner) != null || retained.HistoryFor(project, other) == null)
            throw new Exception("API removal changed the wrong project history");
        await store.UpdateAsync(c => c.Remove(project));
        Console.WriteLine($"PASS {provider} busy guard, interrupted deletion, replacement and isolated cleanup");
    }

    private sealed class ProbeProviders(CloudAccount? linked) : IRefreshProviders
    {
        internal Func<Task>? DuringRead;
        internal int Probes;
        internal List<RefreshKey> Reads { get; } = [];
        internal List<SharedLoginBatch?> SharedReads { get; } = [];
        public Func<Task<string?>> SharedLoginProbe => () =>
        {
            Probes++;
            return Task.FromResult<string?>(null);
        };
        public Task<bool> LoadAsync() => Task.FromResult(true);
        public Task StopReuseAsync() => Task.CompletedTask;
        public Task SaveAsync(AiProvider provider) => Task.CompletedTask;
        public RefreshRequest Create(RefreshKey key, IRefreshableAccount account, Action<RefreshPhase, Exception?> update,
            SharedLoginBatch? batchLogin, bool reuseServer) =>
            new(key, async _ =>
            {
                Reads.Add(key);
                if (DuringRead != null) await DuringRead();
                if (account is not CloudAccount || account == linked) return;
                SharedReads.Add(batchLogin);
                if (batchLogin != null) await batchLogin.Current.Value;
            }, 1, TimeSpan.FromSeconds(5), update);
    }

    // Use the real per-profile lock, but never start another CLI or issue an HTTP request.
    private static async Task CheckActiveRefreshAsync(AiProvider provider, IRefreshableAccount account, bool allowed = true)
    {
        var profile = TerminalProtection.Profile.Capture(account);
        if (!profile.IsBusy()) throw new Exception($"Missing active {provider} test reservation");
        var providers = new ProbeProviders(account as CloudAccount);
        var rows = new AccountDirectory(account is CloudAccount cloud ? [cloud] : [],
            account is CodexAccount codex ? [codex] : [], account is ApiProjectAccount api ? [api] : []);
        var session = new RefreshSession(rows, new(), providers, 1);
        await session.StartAsync(() => Task.CompletedTask, new TestProviders());
        try
        {
            bool warned = false;
            var manual = await session.RefreshAsync(provider, account, RefreshPriority.Manual,
                showBusy: () => { warned = true; return Task.CompletedTask; });
            RefreshKey[] expected = allowed ? [new(provider, account.id)] : [];
            if (manual != allowed || warned == manual || !providers.Reads.SequenceEqual(expected))
                throw new Exception($"Incorrect manual refresh routing for active {provider}");
            providers.Reads.Clear();
            await session.RefreshAllAsync(RefreshPriority.Manual);
            if (!providers.Reads.SequenceEqual(expected) || !profile.IsBusy() ||
                account.HasError || account.IsRefreshing || account.IsRefreshQueued)
                throw new Exception($"Incorrect batch refresh routing for active {provider}");
            if (allowed)
            {
                providers.Reads.Clear();
                if (!await session.RefreshAsync(provider, account, RefreshPriority.Background) ||
                    !providers.Reads.SequenceEqual(expected)) throw new Exception("Scheduled read blocked");
            }
            if (provider == AiProvider.Codex)
            {
                var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                providers.Reads.Clear();
                providers.DuringRead = async () =>
                {
                    began.SetResult();
                    await finish.Task;
                    throw new TerminalBusyException();
                };
                var reading = session.RefreshAsync(provider, account, RefreshPriority.Manual,
                    showBusy: () => { warned = true; return Task.CompletedTask; });
                await began.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var exit = session.WaitForRunningRefreshAsync(new(provider, account.id));
                var duplicate = session.RefreshAsync(provider, account, RefreshPriority.Manual);
                if (exit.IsCompleted || !session.WaitForRunningRefreshAsync(new(provider, "unrelated")).IsCompleted)
                    throw new Exception("Terminal exit waited on the wrong account");
                finish.SetResult();
                await exit.WaitAsync(TimeSpan.FromSeconds(5));
                if (await reading || await duplicate || !warned || !providers.Reads.SequenceEqual(expected) ||
                    account.HasError || account.IsRefreshing || account.IsRefreshQueued)
                    throw new Exception("Deferred terminal read duplicated, reported success or changed login state");
                providers.DuringRead = null;
                if (!await session.RefreshAsync(provider, account, RefreshPriority.Manual) || providers.Reads.Count != 2)
                    throw new Exception("Terminal exit lost its full refresh");
            }
            Console.WriteLine($"PASS active {provider} manual and batch refresh (allowed={allowed}), reservation retained");
        }
        finally { await session.StopAsync(() => Task.CompletedTask, () => Task.CompletedTask); }
    }

    private static async Task CheckSharedCandidatesAsync(CloudAccount linked)
    {
        List<CloudAccount> rows = [linked, new() { email = "first@example.invalid" }];
        var providers = new ProbeProviders(linked);
        var session = new RefreshSession(new(rows, [new CodexAccount()]), new(), providers, 1);
        await session.StartAsync(() => Task.CompletedTask, new TestProviders());
        try
        {
            await session.RefreshAllAsync(RefreshPriority.Manual);
            if (providers.SharedReads is not [null] || providers.Probes != 0)
                throw new Exception("Private agy or Codex counted as a shared login candidate");
            rows.Add(new() { email = "second@example.invalid" });
            await session.RefreshAllAsync(RefreshPriority.Manual);
            if (providers.SharedReads is not [null, { } first, { } second] || first != second || providers.Probes != 1)
                throw new Exception("Multiple shared agy candidates did not reuse one login probe");
            Console.WriteLine("PASS mixed private, shared and Codex batch login selection");
        }
        finally { await session.StopAsync(() => Task.CompletedTask, () => Task.CompletedTask); }
    }

    private static async Task CheckGoogleThenAgyAsync(AccountActions actions, AccountOperations ops, TokenStorageService tokens)
    {
        using var login = ops.TryBegin()!;
        var result = await actions.ConnectGoogleAsync(login, null, false);
        if (result?.Account is not CloudAccount google || ops.Busy || !google.HasGoogleLogin)
            throw new Exception("Google login not saved before the optional second step");
        var saved = await tokens.LoadTokensAsync(google.id);
        if (saved.RefreshToken != "google-fixture") throw new Exception("Missing initial Google credential");
        var root = Environment.GetEnvironmentVariable("TEST_AGY_LINK_ROOT");
        var identity = Environment.GetEnvironmentVariable("TEST_AGY_LINK_EMAIL");
        try
        {
            Environment.SetEnvironmentVariable("TEST_AGY_LINK_ROOT", Path.Combine(AppDataPaths.DataDirectory, "agy-profiles"));
            int verified = 0;
            async Task<AccountResult?> Link(string email)
            {
                Environment.SetEnvironmentVariable("TEST_AGY_LINK_EMAIL", email);
                using var request = ops.TryBegin() ?? throw new Exception("Login reservation still busy");
                var link = await actions.ConnectAgyAsync(request, google, false, _ => verified++, onlyIfUnlinked: true);
                if (await tokens.LoadTokensAsync(google.id) != saved || google.refresh_token != saved.RefreshToken)
                    throw new Exception("agy login changed Google credentials");
                return link;
            }

            if ((await Link("different@example.invalid"))?.ErrorKey != "errors.agy_mismatch" ||
                verified != 0 || google.AgyLinked || actions.AgyProfiles.IsLinked(google.id))
                throw new Exception("Wrong agy identity accepted");
            if ((await Link(google.email))?.Account != google || verified != 1 || !google.AgyLinked || !actions.AgyProfiles.IsLinked(google.id))
                throw new Exception("Matching agy profile was not linked");
            var home = actions.AgyProfiles.CurrentHome(google.id);
            if (home == null || (await Link(google.email))?.ErrorKey == null || verified != 1 ||
                actions.AgyProfiles.CurrentHome(google.id) != home || ops.Busy)
                throw new Exception("Repeated first run replaced the linked home");

            using (WindowsCliTerminal.Reserve(home))
            {
                await CheckActiveRefreshAsync(AiProvider.Antigravity, google);
                var cliOnly = new CloudAccount { id = google.id, email = google.email, AgyLinked = true };
                await CheckActiveRefreshAsync(AiProvider.Antigravity, cliOnly, allowed: false);
                var relink = await actions.ConnectAgyAsync(ops.TryBegin()!, google, false, _ => verified++);
                var delete = await actions.RemoveAsync(ops.TryBegin()!, AiProvider.Antigravity, google,
                    (_, _) => throw new Exception("Removed the active agy account alias"));
                if (relink?.ErrorKey != TerminalBusyException.MessageKey || delete?.ErrorKey != TerminalBusyException.MessageKey ||
                    verified != 1 || await tokens.LoadTokensAsync(google.id) != saved)
                    throw new Exception("Active Google refresh allowed an agy login change or removal");
            }

            // Mac Add discovers the account from the CLI after login. Exercise
            // that lookup with the same synthetic CLI and an existing home.
            var linked = new CloudAccount { id = google.id, email = google.email.ToUpperInvariant(), HasCredentialConflict = true };
            var lookup = AccountActions.CaptureAgyDestinations([linked]);
            linked.HasCredentialConflict = false;
            try
            {
                await actions.AgyProfiles.EnrollAsync(lookup, default);
                throw new Exception("Enrollment accepted a conflicting destination");
            }
            catch (AccountActions.AgyAccountConflictException) { }
            var healthy = AccountActions.CaptureAgyDestinations([linked]);
            if (actions.AgyProfiles.CurrentHome(google.id) != home ||
                healthy(google.email) != google.id || healthy("new@example.invalid") != null)
                throw new Exception("Enrollment replaced the original home or changed healthy account matching");
            Console.WriteLine("PASS agy enrollment blocks conflicting accounts before home replacement");
            await CheckSharedCandidatesAsync(google);
            Console.WriteLine("PASS Google then agy, identity mismatch, retry, retained credentials and duplicate protection");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TEST_AGY_LINK_ROOT", root);
            Environment.SetEnvironmentVariable("TEST_AGY_LINK_EMAIL", identity);
        }
    }
#endif
}

namespace AIUsageMonitor.Services
{
    internal sealed class GoogleRadarService
    {
        internal Task<TokenResponse> AuthorizeAsync(CancellationToken token) => Task.FromResult(new TokenResponse { access_token = "test-access", refresh_token = "google-fixture" });
        internal Task<UserInfo> GetUserInfoAsync(string access, CancellationToken token) =>
            Task.FromResult(new UserInfo { email = "other@example.invalid" });
    }
}
