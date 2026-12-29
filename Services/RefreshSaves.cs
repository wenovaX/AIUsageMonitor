namespace AIUsageMonitor.Services;

// UI-thread state, one writer per physical account file. A second request
// during an in-flight write must not be acknowledged by the first write.
internal sealed class RefreshSaves(Func<AiProvider, Task> save, Action<AiProvider, bool> failureChanged)
{
    private sealed class Writer
    {
        internal bool Dirty;
        internal bool Requested;
        internal bool Failed;
        internal Task Pending = Task.CompletedTask;
    }

    private readonly Dictionary<AiProvider, Writer> _writers = [];

    private static AiProvider Store(AiProvider provider) =>
        provider == AiProvider.GeminiApi ? AiProvider.OpenAiApi : provider;

    internal void MarkChanged(AiProvider provider)
    {
        var key = Store(provider);
        if (!_writers.TryGetValue(key, out var writer))
            _writers.Add(key, writer = new());
        writer.Dirty = true;
    }

    internal void Request(AiProvider provider)
    {
        var key = Store(provider);
        if (!_writers.TryGetValue(key, out var writer) || !writer.Dirty) return;
        writer.Requested = true;
        if (writer.Pending.IsCompleted)
            writer.Pending = WriteAsync(key, writer);
    }

    private async Task WriteAsync(AiProvider store, Writer writer)
    {
        // Publish Pending before calling a store, even for synchronous errors.
        await Task.Yield();
        while (writer.Requested)
        {
            writer.Requested = writer.Dirty = false;
            bool failed = false;
            try
            {
                await save(store);
            }
            catch (Exception ex)
            {
                Log.Error($"Account save failed ({store})", ex);
                // A failure alone never schedules a busy retry. The next idle
                // notification, network pause or final flush will retry it.
                writer.Dirty = failed = true;
            }
            if (writer.Failed == failed) continue;
            writer.Failed = failed;
            failureChanged(store, failed);
        }
    }

    internal void RequestAll()
    {
        foreach (var store in _writers.Keys) Request(store);
    }

    // Called only after all producers have stopped. Retry outstanding changes
    // once, including a failed last write, without looping on a full disk.
    internal async Task<bool> DrainAsync()
    {
        await Task.WhenAll(_writers.Values.Select(w => w.Pending));
        RequestAll();
        await Task.WhenAll(_writers.Values.Select(w => w.Pending));
        return !_writers.Values.Any(w => w.Dirty);
    }
}
