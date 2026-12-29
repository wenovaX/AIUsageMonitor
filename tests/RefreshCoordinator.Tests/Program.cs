using AIUsageMonitor.Views;
using AIUsageMonitor.Services;

// The exclusive scheduler provides the same serialized execution contract as the window dispatcher.
var scheduler = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
await Task.Factory.StartNew(RunAsync, CancellationToken.None, TaskCreationOptions.None, scheduler)
    .Unwrap().WaitAsync(TimeSpan.FromSeconds(15));

static async Task RunAsync()
{
    CheckFullRefreshOrder();
    CheckDetailFeedback();
    CheckNetworkWatcher();
    CheckProbeReentry();
    await CheckActivationAsync();
    await CheckScheduleAsync();
    await RefreshSessionTests.RunAsync();
    await RecoverInterruptedAsync();
    await PauseAndCancelAsync();
    await JoinAndPriorityAsync();
    await StaggerBackgroundAsync();
    await ExclusiveAndShutdownAsync();
    await RetryAfterCleanupAsync();
    await SerializeAntigravityAsync();
    await ParallelIsolatedAsync();
    Console.WriteLine("PASS: single-flight join, manual priority, automatic limit, Mac agy scheduling, provider idle, exclusive cancellation, shutdown drain, and retry cleanup.");
}

static void CheckDetailFeedback()
{
    var state = new DetailRefreshState();
    var a = (AiProvider.Codex, "a");
    var other = (AiProvider.Codex, "b");
    var agy = (AiProvider.Antigravity, "a");
    Check(state.Update(null, null, a, true, false) == DetailFeedback.None, "Closed drawer.");
    Check(state.Update(a, a, agy, true, false) == DetailFeedback.None, "Same id, different provider.");
    Check(state.Update(a, a, other, true, false) == DetailFeedback.None, "Different account.");
    Check(state.Update(a, a, a, false, true, canceled: true) == DetailFeedback.Queued, "Queued is pending.");
    Check(state.Update(a, a, a, true, false) == DetailFeedback.Running, "Promote queued wash.");
    Check(state.Update(a, a, a, true, false) == DetailFeedback.None, "Do not restart on snapshots.");
    Check(state.Update(a, a, other, false, false, false) == DetailFeedback.None, "Unrelated completion.");
    Check(state.Update(a, a, a, false, false, false) == DetailFeedback.Success, "Matching completion.");
    Check(state.Update(a, a, a, false, false) == DetailFeedback.None, "Keep result during render.");
    Check(state.Update(a, a, a, true, false) == DetailFeedback.Running, "Open during refresh.");
    Check(state.Update(other, a, a, false, false, false) == DetailFeedback.None, "Ignore previous account.");
    Check(state.Update(other, a, other, true, false) == DetailFeedback.None, "Wait for drawer swap.");
    state.Reset();
    Check(state.Update(other, other, other, false, false, false) == DetailFeedback.None, "No inherited check.");
    state.Update(a, a, a, true, false);
    Check(state.Update(a, a, a, false, false, true) == DetailFeedback.Failure, "Failed refresh.");
    state.Update(a, a, a, true, false);
    Check(state.Update(a, a, a, false, false, false, true) == DetailFeedback.Clear, "Canceled refresh.");
    state.Update(a, a, a, true, false);
    Check(state.Update(a, a, a, false, false) == DetailFeedback.Clear, "Snapshot alone cannot prove success.");
    Console.WriteLine("PASS: detail refresh identity, transitions and outcomes.");
}

static async Task CheckScheduleAsync()
{
    int runs = 0;
    var started = Signal();
    var release = Signal();
    var waits = new Queue<(TimeSpan Interval, TaskCompletionSource Alarm)>();
    var schedule = new RefreshSchedule(_ =>
    {
        if (++runs != 2) return Task.CompletedTask;
        started.SetResult();
        return release.Task;
    }, (interval, token) =>
    {
        var alarm = Signal();
        waits.Enqueue((interval, alarm));
        token.Register(() => alarm.TrySetCanceled(token));
        return alarm.Task;
    });
    schedule.Set(TimeSpan.FromMinutes(120), immediate: true);
    schedule.Set(TimeSpan.FromMinutes(30));
    schedule.Set(TimeSpan.FromMinutes(5));
    schedule.Set(TimeSpan.FromMinutes(5));
    Check(runs == 1 && waits.Count == 3 && waits.Dequeue().Alarm.Task.IsCanceled &&
        waits.Dequeue().Alarm.Task.IsCanceled, "Changes did not replace the previous wait.");
    waits.Dequeue().Alarm.SetResult();
    await started.Task;
    schedule.Set(TimeSpan.FromMinutes(2));
    waits.Dequeue().Alarm.SetResult();
    await Task.Yield();
    Check(runs == 2, "Overlapping refresh passes.");
    release.SetResult();
    while (waits.Count == 0) await Task.Yield();
    var latest = waits.Dequeue();
    Check(runs == 3 && latest.Interval == TimeSpan.FromMinutes(2), "Latest interval was ignored.");
    schedule.Set(null);
    Check(latest.Alarm.Task.IsCanceled && waits.Count == 0, "Stopped scheduler still ticking.");
    Console.WriteLine("PASS interval replacement, debounce, serialization and stop");
}

static void CheckNetworkWatcher()
{
    bool online = false;
    var events = new List<bool>();
    var timers = new Queue<Action>();
    var polls = new Queue<Action>();
    var watcher = new NetworkWatcher(() => online, (delay, tick) =>
    {
        if (delay == TimeSpan.FromSeconds(30)) { polls.Enqueue(tick); return; }
        Check(delay == TimeSpan.FromSeconds(3), "Reconnect delay changed.");
        timers.Enqueue(tick);
    }, events.Add);
    watcher.Check();
    online = true;
    watcher.Check();
    watcher.Check();
    watcher.Observe(false);
    watcher.Check();
    timers.Dequeue()();
    Check(events.SequenceEqual([true]) && timers.Count == 1, "A stale callback resumed work.");
    online = false;
    timers.Dequeue()();
    Check(events.Count == 1, "Lost connection during stabilization.");
    Check(polls.Count == 1, "Duplicate offline polling.");
    polls.Dequeue()();
    online = true; // No connectivity event.
    polls.Dequeue()();
    timers.Dequeue()();
    polls.Dequeue()();
    Check(polls.Count == 0, "Polling continued after recovery.");
    Check(events.SequenceEqual([true, false]), "Expected exactly one resume.");
    watcher.Observe(false);
    watcher.Check();
    watcher.Stop();
    polls.Dequeue()();
    timers.Dequeue()();
    Check(events.Count == 3, "A stopped watcher resumed work.");
}

static void CheckProbeReentry()
{
    foreach (bool stop in new[] { false, true })
    {
        var changes = new List<bool>();
        var timers = new Queue<Action>();
        Action? interrupt = null;
        var watcher = new NetworkWatcher(() =>
        {
            interrupt?.Invoke();
            return true;
        }, (delay, tick) => { if (delay.TotalSeconds == 3) timers.Enqueue(tick); }, changes.Add);
        watcher.Observe(false);
        interrupt = () => watcher.Observe(false);
        watcher.Check();
        Check(timers.Count == 0, "A stale connection read started stabilization.");
        watcher.Observe(true);
        interrupt = () =>
        {
            if (stop) watcher.Stop();
            else { watcher.Observe(false); watcher.Observe(true); }
        };
        timers.Dequeue()();
        Check(changes.SequenceEqual([true]), "Interrupted confirmation released the queue.");
        if (stop) continue;
        interrupt = null;
        watcher.Check();
        Check(timers.Count == 1, "Interrupted probe lost or duplicated the new timer.");
        timers.Dequeue()();
        Check(changes.SequenceEqual([true, false]), "New confirmation did not recover.");
    }
}

static async Task CheckActivationAsync()
{
    int reads = 0;
    NetworkWatcher? watcher = null;
    Task? nested = null;
    watcher = new NetworkWatcher(() =>
    {
        reads++;
        nested = watcher!.CheckNextTurnAsync();
        return true;
    }, (_, _) => throw new InvalidOperationException("Unexpected poll."), _ => { });

    var resumed = watcher.CheckNextTurnAsync();
    var activated = watcher.CheckNextTurnAsync();
    Check(reads == 0 && resumed == activated, "Inline or duplicate activation probe.");
    await resumed;
    Check(reads == 1 && nested == resumed, "Reentrant activation queued another probe.");
    await watcher.CheckNextTurnAsync();
    Check(reads == 2, "A later activation was lost.");
    var pending = watcher.CheckNextTurnAsync();
    watcher.Stop();
    await pending;
    await watcher.CheckNextTurnAsync();
    Check(reads == 2, "Stopped watcher queried connectivity.");
}

static async Task RecoverInterruptedAsync()
{
    var queue = new RefreshCoordinator(2);
    int interrupted = 0, succeeded = 0, pending = 0;
    var release = Signal();
    var paused = Signal();
    var started = Signal();
    var request = Request("interrupted", async _ =>
    {
        if (++interrupted == 1)
        {
            started.SetResult();
            await release.Task;
            throw new HttpRequestException();
        }
    }) with { OnPhaseChanged = (phase, _) => { if (phase == RefreshPhase.Paused) paused.TrySetResult(); } };
    var first = queue.Enqueue(request, RefreshPriority.Background);
    var second = queue.Enqueue(Request("succeeded", async _ => { succeeded++; await release.Task; }), RefreshPriority.Manual);
    await started.Task;
    await Task.Yield();
    queue.SetOffline(true);
    release.SetResult();
    await Task.WhenAll(paused.Task, second);
    var third = queue.Enqueue(Request("pending", _ => { pending++; return Task.CompletedTask; }), RefreshPriority.Background);
    Check(queue.IsPaused(request.Key) && queue.IsPaused(new(AiProvider.Codex, "pending")) &&
        !queue.IsPaused(new(AiProvider.Codex, "succeeded")) &&
        !queue.IsPaused(new(AiProvider.Antigravity, "pending")), "Paused menu state leaked across accounts");
    Check(first == queue.Enqueue(request, RefreshPriority.Manual), "Offline promotion duplicated the account.");
    Check(!first.IsCompleted && pending == 0 && interrupted == 1, "Work ran offline.");
    queue.SetOffline(false);
    queue.SetOffline(false);
    Check(!queue.IsPaused(request.Key), "Stale paused status after recovery");
    await Task.WhenAll(first, third);
    Check(interrupted == 2 && succeeded == 1 && pending == 1, "Incorrect resume set.");

    int calls = 0;
    await queue.Enqueue(Request("late", _ =>
    {
        if (++calls == 1)
        {
            queue.SetOffline(true);
            queue.SetOffline(false);
            throw new TimeoutException();
        }
        return Task.CompletedTask;
    }), RefreshPriority.Manual);
    Check(calls == 2, "Failure after reconnect was lost.");
}

static async Task PauseAndCancelAsync()
{
    var queue = new RefreshCoordinator(1);
    int calls = 0;
    try
    {
        await queue.Enqueue(Request("auth", _ =>
        {
            calls++;
            queue.SetOffline(true);
            throw new HttpRequestException("auth", null, System.Net.HttpStatusCode.Unauthorized);
        }) with { Attempts = 3 }, RefreshPriority.Manual);
        throw new Exception("Auth failure lost.");
    }
    catch (HttpRequestException) { }
    Check(calls == 1, "Authentication must not be retried as transport failure.");
    var initial = Request("after-save", _ => throw new Exception("Ran offline"));
    var firstRead = queue.Enqueue(initial, RefreshPriority.Manual);
    bool removed = false;
    await queue.RunExclusiveAsync(initial.Key, () => { removed = true; return Task.CompletedTask; });
    Check(removed && firstRead.IsCanceled && !queue.IsPaused(initial.Key), "Pending first refresh prevented removal.");
    Console.WriteLine("PASS offline first refresh cancellation and removal");
    var background = queue.Enqueue(Request("hidden", _ => throw new Exception()), RefreshPriority.Background);
    var manual = queue.Enqueue(Request("exit", _ => throw new Exception()), RefreshPriority.Manual);
    queue.CancelBackground();
    Check(background.IsCanceled && !manual.IsCompleted, "Tray policy lost.");
    await queue.StopAsync();
    Check(manual.IsCanceled, "Shutdown left an offline task pending.");
}

static void CheckFullRefreshOrder()
{
    static int[] Order(int agy, int codex, int slots = 2, bool mac = true,
        RefreshPriority priority = RefreshPriority.Manual)
    {
        var jobs = Enumerable.Range(0, agy + codex)
            .Select(i => (Provider: i < agy ? AiProvider.Antigravity : AiProvider.Codex, Account: i)).ToArray();
        new RefreshCoordinator(slots, limitAntigravity: mac).OrderFullRefresh(jobs, priority);
        Check(jobs.All(j => j.Provider == (j.Account < agy ? AiProvider.Antigravity : AiProvider.Codex)),
            "A provider must stay paired with its original account.");
        return jobs.Select(j => j.Account).ToArray();
    }

    Check(Order(4, 7).SequenceEqual(new[] { 0, 4, 5, 1, 2, 3, 6, 7, 8, 9, 10 }),
        "Stagger the first two agy reads without changing order within a provider.");
    Check(Order(2, 2).SequenceEqual(new[] { 0, 2, 1, 3 }), "Reserve a short read for the tail.");
    var mixed = Enumerable.Range(0, 11).Select(i =>
        (i < 4 ? AiProvider.Antigravity : i < 10 ? AiProvider.Codex : AiProvider.GeminiApi, i)).ToArray();
    new RefreshCoordinator(5).OrderFullRefresh(mixed, RefreshPriority.Manual, row => row == 3);
    Check(mixed.Select(entry => entry.i).SequenceEqual([3, 4, 5, 6, 0, 7, 8, 9, 1, 2, 10]),
        "Long read must start first and Codex launches must overlap both waves of Google reads.");
    foreach (var original in new[] { Order(4, 7, 1), Order(4, 7, 3), Order(4, 7, mac: false),
        Order(4, 7, priority: RefreshPriority.Background), Order(0, 5), Order(1, 5), Order(3, 0), Order(2, 1) })
        Check(original.SequenceEqual(Enumerable.Range(0, original.Length)), "Unexpected batch reordering.");
}

static async Task JoinAndPriorityAsync()
{
    var coordinator = new RefreshCoordinator(1);
    var blocker = Signal();
    var order = new List<string>();
    int idleEvents = 0;
    coordinator.ProviderIdle += _ => idleEvents++;
    var first = coordinator.Enqueue(Request("first", _ => blocker.Task), RefreshPriority.Manual);
    var automatic = coordinator.Enqueue(Request("automatic", _ =>
    {
        order.Add("automatic");
        return Task.CompletedTask;
    }), RefreshPriority.Background);
    var promote = Request("promoted", _ =>
    {
        order.Add("promoted");
        return Task.CompletedTask;
    });
    var original = coordinator.Enqueue(promote, RefreshPriority.Background);
    var joined = coordinator.Enqueue(promote, RefreshPriority.Manual);
    Check(ReferenceEquals(original, joined), "Duplicate requests must join the original task.");

    blocker.SetResult();
    await Task.WhenAll(first, automatic, joined);
    Check(order.SequenceEqual(["promoted", "automatic"]), "The promoted request must run first and only once.");
    Check(idleEvents == 1, "Provider idle notification must fire once per drain.");
}

static async Task StaggerBackgroundAsync()
{
    var coordinator = new RefreshCoordinator(2);
    var release = Signal();
    var firstStarted = Signal();
    var secondStarted = Signal();
    var first = coordinator.Enqueue(Request("first", async _ =>
    {
        firstStarted.SetResult();
        await release.Task;
    }), RefreshPriority.Background);
    var second = coordinator.Enqueue(Request("second", _ =>
    {
        secondStarted.SetResult();
        return Task.CompletedTask;
    }), RefreshPriority.Background);
    await firstStarted.Task;
    await coordinator.Enqueue(Request("manual", _ => Task.CompletedTask), RefreshPriority.Manual);
    Check(!secondStarted.Task.IsCompleted, "The second automatic request must wait while manual work uses the spare slot.");
    release.SetResult();
    await Task.WhenAll(first, second);
}

static async Task ExclusiveAndShutdownAsync()
{
    var coordinator = new RefreshCoordinator(1);
    var started = Signal();
    var cleanup = Signal();
    var entered = Signal();
    var releaseExclusive = Signal();
    var active = coordinator.Enqueue(Request("active", async token =>
    {
        started.SetResult();
        try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
        finally { cleanup.SetResult(); }
    }), RefreshPriority.Manual);
    var waiting = coordinator.Enqueue(Request("waiting", _ =>
        throw new Exception("A canceled pending request ran.")), RefreshPriority.Background);
    await started.Task;

    var exclusive = coordinator.RunExclusiveAsync(new(AiProvider.Codex, null), async () =>
    {
        Check(cleanup.Task.IsCompleted, "Exclusive work must wait for active cleanup.");
        entered.SetResult();
        await releaseExclusive.Task;
    });
    await entered.Task;
    Check(active.IsCanceled && waiting.IsCanceled, "Provider exclusivity must cancel active and pending work.");
    var excluded = coordinator.Enqueue(Request("new", _ => Task.CompletedTask), RefreshPriority.Manual);
    Check(excluded.IsCanceled, "Provider exclusivity must suppress new refresh requests.");
    var stopped = coordinator.StopAsync();
    Check(!stopped.IsCompleted, "Shutdown must wait for exclusive work already in progress.");
    releaseExclusive.SetResult();
    await Task.WhenAll(exclusive, stopped);
    Check(coordinator.Enqueue(Request("after", _ => Task.CompletedTask), RefreshPriority.Manual).IsCanceled,
        "Shutdown must close admission.");
}

static async Task SerializeAntigravityAsync()
{
    var coordinator = new RefreshCoordinator(2, limitAntigravity: true);
    var started = Signal();
    var ranSecond = Signal();
    var firstKey = new RefreshKey(AiProvider.Antigravity, "first");
    var first = coordinator.Enqueue(Request("first", async token =>
    {
        started.SetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
    }) with { Key = firstKey }, RefreshPriority.Manual);
    var second = coordinator.Enqueue(Request("second", _ =>
    {
        ranSecond.SetResult();
        return Task.CompletedTask;
    }) with { Key = new(AiProvider.Antigravity, "second") }, RefreshPriority.Manual);
    await started.Task;
    await coordinator.Enqueue(Request("codex", _ => Task.CompletedTask), RefreshPriority.Manual);
    Check(!ranSecond.Task.IsCompleted, "Codex must bypass the queued second agy job.");
    await coordinator.CancelAsync(firstKey);
    await second;
    Check(first.IsCanceled && ranSecond.Task.IsCompleted, "Canceling agy must release its slot.");
}

static async Task ParallelIsolatedAsync()
{
    var coordinator = new RefreshCoordinator(4, limitAntigravity: true);
    var two = Signal();
    var release = Signal();
    int active = 0, peak = 0;
    RefreshRequest Job(string id) => Request(id, async token =>
    {
        peak = Math.Max(peak, ++active);
        if (active == 2) two.TrySetResult();
        await release.Task.WaitAsync(token);
        active--;
    }) with { Key = new(AiProvider.Antigravity, id), IsolatedAntigravity = true };
    var jobs = Enumerable.Range(1, 4).Select(i =>
        coordinator.Enqueue(Job(i.ToString()), RefreshPriority.Manual)).ToArray();
    await two.Task;
    await coordinator.Enqueue(Request("codex", _ => Task.CompletedTask), RefreshPriority.Manual);
    Check(peak == 2, "Only two isolated manual reads may run together.");
    var background = coordinator.Enqueue(Job("background"), RefreshPriority.Background);
    await coordinator.Enqueue(Request("bypass", _ => Task.CompletedTask), RefreshPriority.Manual);
    Check(peak == 2, "Background work must not overlap manual agy jobs.");
    release.SetResult();
    await Task.WhenAll(jobs.Append(background));
    Check(peak == 2 && active == 0, "All slots should drain.");

    var automatic = Signal();
    var hold = Signal();
    var running = coordinator.Enqueue(Job("auto") with
    {
        ExecuteAsync = async token =>
        {
            automatic.SetResult();
            await hold.Task.WaitAsync(token);
        }
    }, RefreshPriority.Background);
    await automatic.Task;
    var manual = coordinator.Enqueue(Job("manual"), RefreshPriority.Manual);
    await coordinator.Enqueue(Request("unrelated", _ => Task.CompletedTask), RefreshPriority.Manual);
    Check(!manual.IsCompleted, "Manual agy must wait for a running background read.");
    hold.SetResult();
    await Task.WhenAll(running, manual);
}

static async Task RetryAfterCleanupAsync()
{
    var coordinator = new RefreshCoordinator(1);
    int attempts = 0;
    bool cleaned = false;
    await coordinator.Enqueue(Request("retry", async token =>
    {
        if (++attempts == 1)
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            finally { cleaned = true; }
        }
        Check(cleaned, "A retry must begin after the timed-out attempt cleans up.");
    }) with { Attempts = 2, Timeout = TimeSpan.FromMilliseconds(40) }, RefreshPriority.Manual);
    Check(attempts == 2, "A canceled attempt must be retried once.");
}

static RefreshRequest Request(string id, Func<CancellationToken, Task> action) =>
    new(new(AiProvider.Codex, id), action, 1, TimeSpan.FromSeconds(5), (_, _) => { });

static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
