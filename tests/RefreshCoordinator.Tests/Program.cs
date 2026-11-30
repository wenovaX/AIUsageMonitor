using AIUsageMonitor.Services;

// The exclusive scheduler provides the same serialized execution contract as the window dispatcher.
var scheduler = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
await Task.Factory.StartNew(RunAsync, CancellationToken.None, TaskCreationOptions.None, scheduler)
    .Unwrap().WaitAsync(TimeSpan.FromSeconds(15));

static async Task RunAsync()
{
    await JoinAndPriorityAsync();
    await StaggerBackgroundAsync();
    await ExclusiveAndShutdownAsync();
    await RetryAfterCleanupAsync();
    Console.WriteLine("PASS: single-flight join, manual priority, automatic limit, provider idle, exclusive cancellation, shutdown drain, and retry cleanup.");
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
