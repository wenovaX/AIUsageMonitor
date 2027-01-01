using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;
using static AIUsageMonitor.Services.AiProvider;
using static AIUsageMonitor.Services.RefreshPriority;

internal static class RefreshSessionTests
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task Done() => Task.CompletedTask;

    private sealed class Network : IRefreshNetwork
    {
        internal Action<bool>? Change;
        internal bool Stopped;
        public void Start(Action<bool> changed) => Change = changed;
        internal Task Probe = Done();
        public Task CheckAsync() => Probe;
        public void Stop() => Stopped = true;
    }

    private sealed class Providers : IRefreshProviders
    {
        internal Func<RefreshKey, CancellationToken, Task> Read = (_, _) => Done();
        internal Func<AiProvider, Task> Write = _ => Done();
        internal int Loads, Reads;
        internal bool ReuseStopped;
        public Task<bool> LoadAsync() => Task.FromResult(++Loads == 1);
        public Task StopReuseAsync() { ReuseStopped = true; return Done(); }
        public Task SaveAsync(AiProvider provider) => Write(provider);
        internal Func<Task<string?>>? Probe;
        internal List<string?> LoginResults { get; } = [];
        public Func<Task<string?>>? SharedLoginProbe => Probe;
        public RefreshRequest Create(RefreshKey key, IRefreshableAccount account, Action<RefreshPhase, Exception?> update,
            SharedLoginBatch? batchLogin, bool reuseServer) =>
            new(key, async token =>
            {
                Reads++;
                if (key.Provider == Antigravity && batchLogin != null)
                    LoginResults.Add(await batchLogin.Current.Value);
                await Read(key, token);
            }, 1, TimeSpan.FromSeconds(5), update);
    }

    internal static async Task RunAsync()
    {
        LocalizationManager.Initialize("en");
        await ObservationLifecycleAsync();
        await CheckSafeRefreshErrorsAsync();
        await CheckAntigravityOnlyAsync();
        await CheckCliPriorityAsync();
        await CheckLoginRecoveryAsync();
        await CheckSingleSharedCandidateAsync();
        await AccountOperationDuringRefreshAsync();
        await OfflineTerminalExitAsync();
        await OfflineAndShutdownAsync();
        await SharedStorageAsync();
        await SaveStatusAsync();
        await RetryAsync();
        await StopDuringLoadAsync();
        await ResetScheduleAsync();
        await RestartDeadlinesAsync();
        await PartialDeadlinesAsync();
        await VisibilityDeadlinesAsync();
        await VisibilityAsync();
        await NetworkGateAsync();
        await RunningShutdownAsync();
        Console.WriteLine("PASS refresh session startup, offline flush, shared API writer, retries, shutdown and reset deadlines");
    }

    private static async Task CheckSafeRefreshErrorsAsync()
    {
        var cloud = new CloudAccount { access_token = "old", refresh_token = "saved" };
        var codex = new CodexAccount();
        var providers = new Providers();
        var session = new RefreshSession(new([cloud], [codex]), new(), providers, 2);
        await session.StartAsync(Done, new Network());
        providers.Read = (key, _) => key.Provider == Antigravity
            ? throw new GoogleSignInRequiredException(System.Net.HttpStatusCode.BadRequest)
            : throw new CodexCliAuthenticationException("errors.codex_cli_wrong_account");
        await session.RefreshAllAsync(Manual);
        foreach (var language in new[] { "ko", "en" })
        {
            LocalizationManager.Initialize(language);
            var auth = RefreshFailure.Describe(cloud.LastErrorMessage, "Antigravity");
            var wrong = RefreshFailure.Describe(codex.LastErrorMessage, "Codex");
            Check(cloud.HasError && auth.Reconnect && auth.Description.Contains("Antigravity") &&
                !auth.Description.Contains('{') && cloud.refresh_token == "saved" && cloud.access_token == "old",
                "Google sign-in prompt missing or changed credentials");
            Check(codex.HasError && wrong.Reconnect &&
                wrong.Description == LocalizationManager.Text("errors.codex_cli_wrong_account"),
                "Wrong Codex identity did not offer reconnection");
        }
        const string sensitive = "sensitive invalid_grant token expired";
        providers.Read = (_, _) => throw new HttpRequestException(sensitive, null, System.Net.HttpStatusCode.Forbidden);
        await session.RefreshAllAsync(Manual);
        var rejected = RefreshFailure.Describe(cloud.LastErrorMessage, "Antigravity");
        Check(!rejected.Reconnect && rejected.Description == LocalizationManager.Text("errors.api_server_detail") &&
            !cloud.LastErrorMessage.Contains(sensitive) && !rejected.Description.Contains('{') &&
            RefreshFailure.Describe(codex.LastErrorMessage, "Codex").Reconnect,
            "HTTP classification mixed providers or exposed an exception");
        Check(!RefreshFailure.Describe(sensitive, "Codex").Description.Contains(sensitive),
            "Unknown failure rendered unsafe text");
        providers.Read = (_, _) => Done();
        await session.RefreshAllAsync(Manual);
        Check(!cloud.HasError && cloud.LastErrorMessage == "" && !codex.HasError && codex.LastErrorMessage == "",
            "Successful retry left a stale reconnect prompt");
        await session.StopAsync(Done, Done);
        Console.WriteLine("PASS localized subscription refresh errors, sign-in actions and recovery");
    }

    private static async Task CheckAntigravityOnlyAsync()
    {
        var providers = new Providers();
        var accounts = new AccountDirectory([new CloudAccount(), new CloudAccount()], [new CodexAccount()],
            [new ApiProjectAccount { Provider = GeminiApi }]);
        var session = new RefreshSession(accounts, new(), providers, 2);
        await session.StartAsync(Done, new Network());
        var seen = new List<AiProvider>();
        providers.Read = (key, _) => { seen.Add(key.Provider); return Done(); };
        await session.RefreshAllAsync(Manual, Antigravity);
        Check(seen is [Antigravity, Antigravity], "CLI check refreshed an unrelated account or skipped a profile");
        await session.StopAsync(Done, Done);
        Console.WriteLine("PASS CLI recheck refreshes only Antigravity profiles");
    }

    private static async Task CheckCliPriorityAsync()
    {
        foreach (bool mac in new[] { false, true })
        {
            CloudAccount[] rows = [new(), new(), new(), new()];
            rows[0].quotas.Add(new() { ModelId = "agy-gemini", WindowDurationSeconds = 18000,
                CachedUntil = DateTimeOffset.UtcNow.AddHours(1) });
            rows[1].quotas.Add(new() { ModelId = "gemini", WindowDurationSeconds = 18000 });
            rows[2].quotas.Add(new() { ModelId = "agy-gemini", WindowDurationSeconds = 604800 });
            rows[3].quotas.Add(new() { ModelId = "agy-gemini", WindowDurationSeconds = 18000 });
            var original = rows.Select(a => a.id).ToArray();
            var starts = new List<string>();
            var providers = new Providers { Read = (key, _) => { starts.Add(key.AccountId!); return Done(); } };
            var session = new RefreshSession(new(rows, []), new(), providers, 2, menuBar: mac);
            await session.StartAsync(Done, new Network());
            await session.RefreshAllAsync(Manual);
            Check(starts.SequenceEqual(mac ? original : [original[2], original[3], original[0], original[1]]),
                "Manual refresh did not prioritize verified CLI windows or changed Mac order");
            Check(rows.Select(a => a.id).SequenceEqual(original), "Changed account display order");
            starts.Clear();
            session.Configure(true, 30);
            await session.RefreshAllAsync(Background);
            Check(starts.SequenceEqual(original), "Automatic refresh reordered accounts");
            await session.StopAsync(Done, Done);
        }
        Console.WriteLine("PASS manual CLI priority, stable display, automatic and Mac order");
    }

    private static async Task CheckLoginRecoveryAsync()
    {
        foreach (string? initial in new[] { null, "old" })
        {
            var network = new Network();
            int probes = 0, reads = 0;
            var providers = new Providers
            {
                Probe = () => Task.FromResult(++probes == 1 ? initial : "restored"),
                Read = (_, _) =>
                {
                    if (++reads != 1) return Done();
                    network.Change!(true);
                    network.Change!(false);
                    throw new TimeoutException();
                }
            };
            var session = new RefreshSession(new([new() { email = "a@example.com" },
                new() { email = "b@example.com" }], []), new(), providers, 1);
            await session.StartAsync(Done, network);
            await session.RefreshAllAsync(Manual);
            Check(reads == 3 && probes == 2 && providers.LoginResults.SequenceEqual([initial, "restored", "restored"]),
                "Reconnect reused a stale shared login or probed once per account");
            await session.StopAsync(Done, Done);
        }
        Console.WriteLine("PASS fresh shared login after reconnect, once per network generation");
    }

    private static async Task CheckSingleSharedCandidateAsync()
    {
        var providers = new Providers { Probe = () => Task.FromResult<string?>("unexpected") };
        var row = new CloudAccount { email = "single@example.com" };
        var session = new RefreshSession(new([row, new() { email = "" }], [new CodexAccount()],
            [new ApiProjectAccount { Provider = GeminiApi }]), new(), providers, 3);
        await session.StartAsync(Done, new Network());
        await session.RefreshAllAsync(Manual);
        await session.RefreshAsync(Antigravity, row, Manual);
        Check(providers.Reads == 5 && providers.LoginResults.Count == 0,
            "Single eligible account caused a redundant batch login");
        await session.StopAsync(Done, Done);
        Console.WriteLine("PASS single shared candidate in mixed batch and individual refresh");
    }

    private sealed class Input : IObservedProvider
    {
        public ProviderDescriptor Descriptor { get; } = new((AiProvider)77, "Input", (AiProvider)77,
            "•", "Codex", ProviderPlatform.Desktop, ProviderConnection.Observation, 50, "Input");
        internal bool Stopped;
        internal readonly TaskCompletionSource Starting = Signal();
        internal bool BlockStartup;
        internal List<ObservedAccount> Rows { get; } = [];
        public IReadOnlyList<ObservedAccount> Accounts => Rows;
        public Task StartAsync(Action<ObservedAccount> changed, CancellationToken token)
        {
            Starting.SetResult();
            return BlockStartup ? Task.Delay(Timeout.Infinite, token) : Done();
        }
        public Task StopAsync() { Stopped = true; return Done(); }
        public Task<ObservedAccount> AddAsync(CancellationToken token) => throw new NotSupportedException();
        public Task RemoveAsync(ObservedAccount account, CancellationToken token) => throw new NotSupportedException();
    }

    private static async Task ObservationLifecycleAsync()
    {
        var input = new Input { BlockStartup = true };
        var interrupted = new RefreshSession(new([], [], observations: [input]), new(), new Providers(), 1);
        var startup = interrupted.StartAsync(Done, new Network());
        await input.Starting.Task;
        await interrupted.StopAsync(Done, Done);
        await startup;
        Check(!interrupted.Loaded && input.Stopped, "Interrupted observation startup leaked");

        input = new Input();
        var past = DateTimeOffset.UtcNow.AddMinutes(-1);
        input.Rows.Add(new(input.Descriptor, "same", "Input")
        {
            Quotas = [new("short", 100, 100, past, WindowDurationSeconds: 18000)]
        });
        var polling = new CodexAccount { id = "same", PrimaryWindowSeconds = 18000,
            primaryUsedPercent = 100, PrimaryResetAt = past.ToUnixTimeSeconds() };
        var directory = new AccountDirectory([], [polling], observations: [input]);
        var cache = new ProviderSnapshots();
        var fired = Signal();
        List<AiProvider> calls = [];
        var timer = new ResetRefreshSchedule(directory, () => cache.Read(directory, false),
            (provider, _) => { calls.Add(provider); fired.TrySetResult(); });
        timer.Start();
        timer.Wake();
        await fired.Task;
        await timer.StopAsync();
        Check(calls.SequenceEqual([Codex]) && directory.RefreshBatch(null) is [{ Provider: Codex }],
            "Local observation scheduled a quota request or displaced a polling account");
        Console.WriteLine("PASS observation startup cancellation, mixed polling and reset exclusion");
    }

    private static async Task AccountOperationDuringRefreshAsync()
    {
        foreach (bool cancel in new[] { true, false })
        {
            var account = new CodexAccount();
            var rows = new[] { account };
            var providers = new Providers();
            var session = new RefreshSession(new([], rows), new(), providers, 1);
            var operations = session.Operations;
            Check(operations.TryBegin() == null, "Account prompt accepted before load");
            await session.StartAsync(Done, new Network());
            var running = Signal();
            var unwinding = Signal();
            var release = Signal();
            providers.Read = async (_, token) =>
            {
                running.SetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally
                {
                    unwinding.SetResult();
                    await release.Task;
                }
            };
            var refresh = session.RefreshAsync(Codex, account, Manual);
            await running.Task;
            using var request = operations.TryBegin()!;
            bool committed = false;
            var operation = request.RunAsync(async () =>
            {
                await request.ExclusiveAsync(new(Codex, account.id), account, () =>
                {
                    committed = true;
                    return Done();
                });
                return new();
            }, "stale");
            await unwinding.Task;
            Check(!operation.IsCompleted && operations.TryBegin() == null, "Concurrent mutation accepted");
            if (cancel) operations.Cancel();
            else rows[0] = new CodexAccount { id = account.id };
            release.SetResult();
            await refresh;
            var result = await operation;
            Check(!committed && (cancel ? result == null : result?.ErrorKey == "stale"),
                "Cancellation or account replacement was ignored while waiting for refresh");
            using var retry = operations.TryBegin();
            Check(retry != null, "Failed operation blocked retry");
            await session.StopAsync(Done, Done);
        }
        Console.WriteLine("PASS cancellation and identity recheck while a refresh releases the account");
    }

    private static async Task OfflineTerminalExitAsync()
    {
        foreach (var outcome in new[] { "reconnect", "remove", "stop" })
        {
            var row = new CodexAccount();
            var rows = new List<CodexAccount> { row, new() };
            var key = new RefreshKey(Codex, row.id);
            var providers = new Providers();
            var network = new Network();
            var session = new RefreshSession(new([], rows), new(), providers, 1);
            await session.StartAsync(Done, network);
            session.Configure(false, 30);
            network.Change!(true);
            Check(!await session.RefreshAfterTerminalAsync(Codex, row, () => Task.FromResult(false)) &&
                !session.IsPaused(key), "Changed terminal target queued a read");
            var exit = session.RefreshAfterTerminalAsync(Codex, row, () => Task.FromResult(true));
            Check(!exit.IsCompleted && session.IsPaused(key) && providers.Reads == 0,
                "Terminal exit was lost or ran offline");
            if (outcome == "reconnect")
            {
                var duplicate = session.RefreshAsync(Codex, row, Manual);
                network.Change!(false);
                Check(await exit && await duplicate && providers.Reads == 1 && !session.IsPaused(key),
                    "Offline terminal exit was dropped or read twice");
            }
            else
            {
                if (outcome == "remove")
                    await session.RunExclusiveAsync(key, () => { rows.Remove(row); return Done(); });
                else await session.StopAsync(Done, Done);
                network.Change!(false);
                Check(!await exit && providers.Reads == 0 && !session.IsPaused(key),
                    "An offline terminal read survived removal or shutdown");
            }
            await session.StopAsync(Done, Done);
        }
        Console.WriteLine("PASS offline terminal exit with polling disabled, reconnect, deduplication, removal and shutdown");
    }

    private static async Task OfflineAndShutdownAsync()
    {
        var first = new CodexAccount();
        var second = new CodexAccount();
        var providers = new Providers();
        var network = new Network();
        var session = new RefreshSession(new([], [first, second]), new(), providers, 1);
        await session.StartAsync(Done, network);
        await session.StartAsync(Done, network);
        Check(providers.Loads == 1 && session.ProjectsLoaded, "Duplicate load");
        var saving = Signal();
        var saved = Signal();
        var done = Signal();
        int writes = 0;
        providers.Write = async store =>
        {
            Check(store == Codex, "Wrong store");
            writes++;
            saving.TrySetResult();
            await saved.Task;
        };
        session.Updated += () =>
        {
            Check(writes == 0, "Stored a partial batch before idle");
            network.Change!(true);
            done.TrySetResult();
        };
        var batch = session.RefreshAllAsync(Manual);
        await done.Task;
        await saving.Task;
        Check(session.IsPaused(new(Codex, second.id)) && !batch.IsCompleted && writes == 1, "Paused queue lost changes");

        using var login = session.Operations.TryBegin()!;
        var rollback = Signal();
        var token = CancellationToken.None;
        var work = login.RunAsync(async () =>
        {
            token = login.Token;
            await rollback.Task;
            token.ThrowIfCancellationRequested();
            return new();
        }, "failed");
        bool settings = false;
        var stop = session.StopAsync(Done, () => { settings = true; return Done(); });
        Check(session.Stopping && token.IsCancellationRequested && network.Stopped && providers.ReuseStopped,
            "Shutdown failed to cancel producers");
        Check(ReferenceEquals(stop, session.StopAsync(Done, Done)), "More than one shutdown");
        network.Change!(false);
        Check(!await session.RefreshAsync(Codex, second, Manual) && providers.Reads == 1, "Shutdown accepted work");
        await batch;
        Check(!settings && !stop.IsCompleted, "Shutdown did not wait for login cleanup");
        rollback.SetResult();
        Check(await work == null, "Cancelled login reported success");
        await Task.Yield();
        Check(!settings && !stop.IsCompleted, "Shutdown did not wait for disk");
        saved.SetResult();
        await stop;
        Check(writes == 1 && settings, "Settings were not flushed after accounts");
    }

    private static async Task SharedStorageAsync()
    {
        var open = new ApiProjectAccount { Provider = OpenAiApi };
        var gemini = new ApiProjectAccount { Provider = GeminiApi };
        var providers = new Providers();
        var session = new RefreshSession(new([], [], [open, gemini]), new(), providers, 2);
        var started = Signal();
        var release = Signal();
        int version = 0, writers = 0, max = 0;
        List<int> snapshots = [];
        providers.Read = (_, _) => { version++; return Done(); };
        providers.Write = async _ =>
        {
            snapshots.Add(version);
            max = Math.Max(max, ++writers);
            started.TrySetResult();
            await release.Task;
            writers--;
        };
        await session.StartAsync(Done, new Network());
        await session.RefreshAsync(OpenAiApi, open, Manual);
        await started.Task;
        await session.RefreshAsync(GeminiApi, gemini, Manual);
        await session.RefreshAsync(OpenAiApi, open, Manual);
        var stop = session.StopAsync(Done, Done);
        Check(!stop.IsCompleted, "Shared writer not awaited");
        release.SetResult();
        await stop;
        Check(max == 1 && snapshots.SequenceEqual([1, 3]), "Shared file interleaved writes or dropped latest version");
    }

    private static async Task SaveStatusAsync()
    {
        var open = new ApiProjectAccount { Provider = OpenAiApi };
        var gemini = new ApiProjectAccount { Provider = GeminiApi };
        var providers = new Providers();
        var network = new Network();
        var directory = new AccountDirectory([], [], [open, gemini]);
        var snapshots = new ProviderSnapshots();
        var session = new RefreshSession(directory, snapshots, providers, 2);
        await session.StartAsync(Done, network);
        int writes = 0;
        providers.Write = _ => ++writes <= 2 ? Task.FromException(new IOException()) : Done();
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            await session.RefreshAsync(GeminiApi, gemini, Manual);
            while (writes < attempt) await Task.Yield();
            Check(gemini.HasError && open.HasError &&
                snapshots.Read(directory, false).All(a => a.HasError), "A read cleared the shared save error");
        }

        providers.Read = (_, _) => Task.FromException(new UnauthorizedAccessException("fixture"));
        await session.RefreshAsync(OpenAiApi, open, Manual);
        // A shared-file retry must clear save errors without clearing a concurrent read error.
        network.Change!(true);
        while (writes < 3) await Task.Yield();
        Check(!gemini.HasError && gemini.LastErrorMessage == "" &&
            open.HasError && open.LastErrorMessage == "fixture", "Wrong status after writer recovery");
        Check(snapshots.Read(directory, false).Single(a => a.HasError).Provider == OpenAiApi,
            "Stale API error after writer recovery");
        await session.StopAsync(Done, Done);
        Check(session.FinalSaveSucceeded, "Recovered writer was marked dirty");
        Console.WriteLine("PASS repeated shared API save failures, retry and independent refresh errors");
    }

    private static async Task RetryAsync()
    {
        var providers = new Providers();
        var api = new ApiProjectAccount { Provider = GeminiApi };
        var cli = new CodexAccount();
        var session = new RefreshSession(new([], [cli], [api]), new(), providers, 2);
        await session.StartAsync(Done, new Network());
        var failed = Signal();
        int writes = 0, warnings = 0;
        providers.Write = _ => ++writes <= 2 ? Task.FromException(new IOException()) : Done();
        session.SaveFailed += p => { if (p == Codex) warnings++; };
        session.Invalidated += () => failed.TrySetResult();
        await session.RefreshAllAsync(Manual);
        await failed.Task;
        Check(api.HasError && !string.IsNullOrWhiteSpace(api.LastErrorMessage), "Missing API error");
        await session.StopAsync(Done, Done);
        Check(writes == 4 && warnings == 1, "Final retry missing or repeated warning");

        int attempts = 0;
        var broken = new RefreshSaves(_ => { attempts++; throw new IOException(); }, (_, _) => { });
        broken.MarkChanged(Codex);
        broken.Request(Codex);
        Check(!await broken.DrainAsync() && attempts == 2, "Permanent failure concealed or unbounded retries");
    }

    private static async Task StopDuringLoadAsync()
    {
        var providers = new Providers();
        var session = new RefreshSession(new([], []), new(), providers, 1);
        var release = Signal();
        var load = session.StartAsync(() => release.Task, new Network());
        var stop = session.StopAsync(Done, Done);
        Check(!stop.IsCompleted, "Shutdown raced initial cleanup");
        release.SetResult();
        await Task.WhenAll(load, stop);
        Check(!session.Loaded && providers.Loads == 0, "Loading restarted during shutdown");
    }

    private sealed class Clock
    {
        internal DateTime Now = new(2026, 1, 1, 12, 0, 0);
        private TaskCompletionSource? _alarm;
        private TimeSpan _wait;
        internal bool Waiting => _alarm is { Task.IsCompleted: false };

        internal Task Delay(TimeSpan wait, CancellationToken token)
        {
            Check(!Waiting, "Overlapping scheduled waits");
            _wait = wait;
            var alarm = _alarm = Signal();
            token.Register(() => alarm.TrySetCanceled(token));
            return alarm.Task;
        }

        internal async Task ExpectAsync(TimeSpan wait)
        {
            while (!Waiting) await Task.Yield();
            Check(_wait == wait, $"Expected next poll in {wait}, got {_wait}");
        }

        internal void Tick()
        {
            Now += _wait;
            _alarm!.SetResult();
        }
    }

    private static async Task RestartDeadlinesAsync()
    {
        var clock = new Clock();
        var first = new CodexAccount { last_updated = clock.Now.AddMinutes(-25) };
        var second = new CloudAccount { last_updated = clock.Now.AddMinutes(-17) };
        var input = new Input();
        input.Rows.Add(new(input.Descriptor, "observed", "Input"));
        var providers = new Providers();
        List<AiProvider> calls = [];
        providers.Read = (key, _) =>
        {
            calls.Add(key.Provider);
            if (key.Provider == Codex) first.last_updated = clock.Now;
            else second.last_updated = clock.Now;
            return Done();
        };
        var session = new RefreshSession(new([second], [first], observations: [input]), new(), providers, 1,
            now: () => clock.Now, delay: clock.Delay);
        await session.StartAsync(Done, new Network());
        session.Configure(true, 30, immediate: true);
        await clock.ExpectAsync(TimeSpan.FromMinutes(5));
        Check(calls.Count == 0, "Restart refreshed cached accounts early");
        clock.Tick();
        await clock.ExpectAsync(TimeSpan.FromMinutes(8));
        Check(calls is [Codex], "First deadline refreshed a fresh neighbor");
        clock.Tick();
        await clock.ExpectAsync(TimeSpan.FromMinutes(22));
        Check(calls is [Codex, Antigravity], "Second deadline skipped or duplicated a provider");
        await session.StopAsync(Done, Done);
        Check(!clock.Waiting, "Shutdown left a poll scheduled");
        Console.WriteLine("PASS restart at 25/30 minutes, independent deadlines and observation exclusion");
    }

    private static async Task PartialDeadlinesAsync()
    {
        var clock = new Clock();
        var failed = new CodexAccount();
        var unchanged = new CloudAccount();
        var cached = new ApiProjectAccount { Provider = GeminiApi, last_updated = clock.Now.AddMinutes(-25) };
        List<AiProvider> calls = [];
        var providers = new Providers();
        providers.Read = (key, _) =>
        {
            calls.Add(key.Provider);
            if (key.Provider == Codex) throw new IOException("fixture");
            if (key.Provider == GeminiApi) cached.last_updated = clock.Now;
            else clock.Now = clock.Now.AddMinutes(6);
            return Done();
        };
        var session = new RefreshSession(new([unchanged], [failed], [cached]), new(), providers, 1,
            now: () => clock.Now, delay: clock.Delay);
        await session.StartAsync(Done, new Network());
        session.Configure(true, 30, immediate: true);
        await clock.ExpectAsync(TimeSpan.FromSeconds(1));
        Check(calls is [Antigravity, Codex] && failed.HasError, "Partial startup selected the wrong rows");
        clock.Tick();
        await clock.ExpectAsync(TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(1));
        Check(calls is [Antigravity, Codex, GeminiApi], "Missed deadline or repeated unchanged rows");
        session.OnWindowVisibilityChanged();
        session.OnWindowVisibilityChanged();
        await clock.ExpectAsync(TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(1));
        Check(calls.Count == 3, "Visibility changes bypassed the retry interval");
        await session.RefreshAllAsync(Manual, Codex);
        Check(calls is [Antigravity, Codex, GeminiApi, Codex], "Retry guard blocked a manual refresh");
        clock.Tick();
        await clock.ExpectAsync(TimeSpan.FromSeconds(1));
        Check(calls is [Antigravity, Codex, GeminiApi, Codex, Antigravity, Codex], "Retry guard never expired");
        await session.StopAsync(Done, Done);
        Console.WriteLine("PASS deadlines during a slow pass, failed and unchanged rows, manual override");
    }

    private static async Task VisibilityDeadlinesAsync()
    {
        foreach (bool menuBar in new[] { false, true })
        {
            var clock = new Clock();
            var row = new CodexAccount { last_updated = clock.Now.AddMinutes(-25) };
            var providers = new Providers();
            var session = new RefreshSession(new([], [row]), new(), providers, 1, menuBar,
                now: () => clock.Now, delay: clock.Delay);
            await session.StartAsync(Done, new Network());
            session.Configure(true, 30, immediate: true);
            await clock.ExpectAsync(TimeSpan.FromMinutes(5));
            session.OnWindowVisibilityChanged();
            Check(clock.Waiting, "Hiding to tray or menu bar suspended a scheduled refresh");
            clock.Tick();
            await clock.ExpectAsync(TimeSpan.FromMinutes(30));
            session.OnWindowVisibilityChanged();
            Check(providers.Reads == 1, "Visibility change lost or duplicated a due refresh");
            session.Configure(false, 30);
            session.OnWindowVisibilityChanged();
            session.OnWindowVisibilityChanged();
            Check(!clock.Waiting && providers.Reads == 1, "Disabled polling resumed on show");
            await session.StopAsync(Done, Done);
        }
        Console.WriteLine("PASS tray and menu bar deadlines, no duplicate on show, disabled polling stays off");
    }

    private static async Task VisibilityAsync()
    {
        foreach (bool menuBar in new[] { false, true })
        {
            var providers = new Providers();
            var account = new CodexAccount();
            var session = new RefreshSession(new([], [account]), new(), providers, 1, menuBar);
            await session.StartAsync(Done, new Network());
            var started = Signal();
            var canceled = Signal();
            providers.Read = async (_, token) =>
            {
                started.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { canceled.TrySetResult(); }
            };
            session.Configure(true, 30, immediate: true);
            await started.Task;
            session.OnWindowVisibilityChanged();
            await Task.Yield();
            Check(!canceled.Task.IsCompleted, "Hiding interrupted a running refresh");
            session.OnWindowVisibilityChanged();
            Check(providers.Reads == 1, "Show duplicated an active refresh");
            session.Configure(false, 30);
            await canceled.Task;
            await session.StopAsync(Done, Done);
            Check(!account.IsRefreshing && !account.IsRefreshQueued, "Background request survived disable");
        }
    }

    private static async Task NetworkGateAsync()
    {
        foreach (var state in new[] { "online", "offline", "hidden", "disabled", "stopped" })
        {
            var providers = new Providers();
            var session = new RefreshSession(new([], [new CodexAccount()]), new(), providers, 1);
            var release = Signal();
            var network = new Network { Probe = release.Task };
            await session.StartAsync(Done, network);
            session.Configure(true, 30);
            var pass = session.RefreshAllAsync(Background);
            Check(!pass.IsCompleted && providers.Reads == 0, "Refresh bypassed pending network check.");
            switch (state)
            {
                case "offline": network.Change!(true); break;
                case "hidden": session.OnWindowVisibilityChanged(); break;
                case "disabled": session.Configure(false, 30); break;
                case "stopped": await session.StopAsync(Done, Done); break;
            }
            release.SetResult();
            if (state == "offline")
            {
                await Task.Yield();
                Check(session.IsOffline && providers.Reads == 0, "Offline resume launched a request.");
                network.Change!(false);
            }
            await pass;
            Check(providers.Reads == (state is "online" or "offline" or "hidden" ? 1 : 0), $"Unexpected refresh after {state}.");
            await session.StopAsync(Done, Done);
        }
    }

    private static async Task RunningShutdownAsync()
    {
        var providers = new Providers();
        var account = new CodexAccount();
        var session = new RefreshSession(new([], [account]), new(), providers, 1);
        var started = Signal();
        var release = Signal();
        bool saved = false, flushed = false;
        Task? reentrant = null;
        providers.Read = async (_, token) =>
        {
            using var registration = token.Register(() => reentrant = session.StopAsync(Done, Done));
            started.SetResult();
            await release.Task; // The provider committed its reading just as cancellation arrived.
        };
        providers.Write = _ => { saved = true; return Done(); };
        await session.StartAsync(Done, new Network());
        session.Configure(true, 30, immediate: true);
        await started.Task;
        var stop = session.StopAsync(Done, () => { flushed = saved; return Done(); });
        Check(ReferenceEquals(reentrant, stop) && !stop.IsCompleted, "Reentrant stop did not join the same drain");
        release.SetResult();
        await stop;
        Check(saved && flushed, "Last completed reading was not persisted before settings");
    }

    private static async Task ResetScheduleAsync()
    {
        var account = new CodexAccount { PrimaryWindowSeconds = 18000, primaryUsedPercent = 100,
            PrimaryResetAt = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds() };
        var directory = new AccountDirectory([], [account]);
        var cache = new ProviderSnapshots();
        int reads = 0, checks = 0;
        var timer = new ResetRefreshSchedule(directory, () => { checks++; return cache.Read(directory, false); },
            (_, _) => reads++);
        for (int i = 1; i <= 2; i++)
        {
            timer.Start();
            timer.Wake();
            while (checks < i) await Task.Yield();
            await timer.StopAsync();
        }
        Check(reads == 1, "The same deadline refreshed more than once");
    }
}
