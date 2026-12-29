using AIUsageMonitor;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

// Reset owns termination until both refresh shutdown and disk cleanup complete.
var reset = new MacShutdown();
var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var cleaning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var cleaned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
int exits = 0, duplicateStops = 0;
Task MenuQuit() => reset.RunAsync(() =>
{
    duplicateStops++;
    return Task.CompletedTask;
}, () => exits++);

var operation = reset.RunAsync(async () =>
{
    await MenuQuit(); // synchronous re-entry
    await stopped.Task;
    cleaning.SetResult();
    await cleaned.Task;
}, () => exits++);
Check(reset.Started, "Shutdown not reserved before the first await.");
await MenuQuit();
stopped.SetResult();
await cleaning.Task.WaitAsync(TimeSpan.FromSeconds(5));
await MenuQuit();
Check(exits == 0 && duplicateStops == 0, "Menu interrupted reset.");
cleaned.SetResult();
await operation;
await MenuQuit();
Check(exits == 1 && duplicateStops == 0, "Repeated shutdown.");

// Native callbacks must not leak synchronous or asynchronous failures.
foreach (Func<Task> fail in new Func<Task>[]
{
    () => throw new IOException(),
    async () => { await Task.Yield(); throw new IOException(); },
    () => Task.FromCanceled(new CancellationToken(true))
})
{
    var shutdown = new MacShutdown();
    int calls = 0;
    await shutdown.RunAsync(fail, () => { calls++; throw new InvalidOperationException(); });
    await shutdown.RunAsync(fail, () => calls++);
    Check(calls == 1, "Failed shutdown skipped or duplicated quit.");
}
Console.WriteLine("Mac shutdown and callback checks passed.");
