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
        public void Check() { }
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
        public Lazy<Task<string?>>? BatchLogin((AiProvider, IRefreshableAccount)[] accounts) => null;
        public RefreshRequest Create(RefreshKey key, IRefreshableAccount account, Action<RefreshPhase, Exception?> update,
            Lazy<Task<string?>>? batchLogin, bool reuseServer) =>
            new(key, token => { Reads++; return Read(key, token); }, 1, TimeSpan.FromSeconds(5), update);
    }

    internal static async Task RunAsync()
    {
        LocalizationManager.Initialize("en");
        await ObservationLifecycleAsync();
        await AccountOperationDuringRefreshAsync();
        await OfflineAndShutdownAsync();
        await SharedStorageAsync();
        await RetryAsync();
        await StopDuringLoadAsync();
        await ResetScheduleAsync();
        await VisibilityAsync();
        await RunningShutdownAsync();
        Console.WriteLine("PASS refresh session startup, offline flush, shared API writer, retries, shutdown and reset deadlines");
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
        var broken = new RefreshSaves(_ => { attempts++; throw new IOException(); }, _ => { });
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
            session.SetWindowHidden(true);
            await Task.Yield();
            Check(menuBar != canceled.Task.IsCompleted, "Wrong background policy on hide");
            if (!menuBar)
            {
                await canceled.Task;
                while (account.IsRefreshing) await Task.Yield();
                providers.Read = (_, _) => Done();
                session.SetWindowHidden(false);
                while (providers.Reads != 2) await Task.Yield();
            }
            session.Configure(false, 30);
            await canceled.Task;
            await session.StopAsync(Done, Done);
            Check(!account.IsRefreshing && !account.IsRefreshQueued, "Background request survived disable");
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
