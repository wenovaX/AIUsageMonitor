using AIUsageMonitor.Services;

namespace AIUsageMonitor;

// AppKit and UIKit deliver these commands on the UI thread. Claim termination
// before the first await, including the reset work that runs after refresh stops.
internal sealed class MacShutdown
{
    internal bool Started { get; private set; }

    internal async Task RunAsync(Func<Task> prepare, Action quit)
    {
        if (Started) return;
        Started = true;
        await MacCallback.RunAsync(prepare);
        MacCallback.Invoke(quit);
    }
}

// Native event handlers cannot observe a failed Task. Keep the boundary here so
// callers inside the app (notably storage migration) can still detect failures.
internal static class MacCallback
{
    internal static void Invoke(Action callback)
    {
        try { callback(); }
        catch (Exception ex) { Log.Error("Mac event failed", ex); }
    }

    internal static async Task RunAsync(Func<Task> callback)
    {
        try { await callback(); }
        catch (Exception ex) { Log.Error("Mac event failed", ex); }
    }
}
