namespace AIUsageMonitor.Services;

internal enum UiOperation { Workspace, Viewport, Search, ResetCue, Activation, Network, WindowMessage, Dialog, Tray }

// Dispatcher callbacks can run after the initiating task and its catch have returned.
// Keep the diagnostic at the callback boundary, before WinRT takes over.
internal static class UiCallback
{
    internal static void Run(UiOperation operation, Action action) =>
        Run(operation, action, static callback => callback());

    internal static void Run<T>(UiOperation operation, T target, Action<T> action)
    {
        try { action(target); }
        catch (Exception error) when (error is not (OutOfMemoryException or AccessViolationException))
        {
#if WINDOWS
            SessionLog.Record(SessionEvent.UiCallbackFailed, error, operation: operation);
#else
            Log.Error($"UI callback failed ({operation})", error);
#endif
        }
    }
}
