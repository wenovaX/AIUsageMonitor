using Microsoft.Maui.Dispatching;
using Microsoft.Maui.Networking;

namespace AIUsageMonitor.Services;

internal sealed class RefreshNetwork(Microsoft.Maui.Controls.Window? window, IDispatcher dispatcher) : IRefreshNetwork
{
    private NetworkWatcher? _network;
    private IConnectivity? _connectivity;

    private static bool HasConnection(NetworkAccess access) =>
        access is NetworkAccess.Internet or NetworkAccess.Unknown;

    private static bool ReadConnection()
    {
        try { return HasConnection(Connectivity.Current.NetworkAccess); }
        catch (Exception) { return true; } // Unsupported status must not disable refresh.
    }

    public Task CheckAsync()
    {
#if WINDOWS
        // The Windows connectivity query can pump a second deactivation
        // between MAUI's Resumed and Activated callbacks.
        return _network?.CheckNextTurnAsync() ?? Task.CompletedTask;
#else
        _network?.Check();
        return Task.CompletedTask;
#endif
    }

    public void Start(Action<bool> offlineChanged)
    {
        // The watcher can recover a paused queue even when OS notifications are unavailable.
        try
        {
            var connectivity = Connectivity.Current;
            connectivity.ConnectivityChanged += OnConnectivityChanged;
            _connectivity = connectivity;
        }
        catch (Exception ex)
        {
            Log.Error("Network notifications unavailable", ex);
#if WINDOWS
            SessionLog.Record(SessionEvent.NetworkWatcherUnavailable);
#endif
        }
        _network = new NetworkWatcher(ReadConnection,
            (delay, action) => dispatcher.DispatchDelayed(delay, () => UiCallback.Run(UiOperation.Network, action)),
            offlineChanged);
        if (window != null)
        {
            window.Resumed += CheckConnection;
            window.Activated += CheckConnection;
        }
#if WINDOWS
        try { Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged; }
        catch (InvalidOperationException ex) { Log.Error("Power notifications unavailable", ex); }
#endif
        _network.Check();
    }

    public void Stop()
    {
        if (_network == null) return;
        _network.Stop();
        _network = null;
        if (_connectivity != null) _connectivity.ConnectivityChanged -= OnConnectivityChanged;
        _connectivity = null;
#if WINDOWS
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
#endif
        if (window == null) return;
        window.Resumed -= CheckConnection;
        window.Activated -= CheckConnection;
    }

    private void CheckConnection(object? sender, EventArgs args) => _ = CheckAsync();

#if WINDOWS
    private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs args)
    {
        if (args.Mode == Microsoft.Win32.PowerModes.Resume && _network is { } network)
            PostObservation(() => _ = network.CheckNextTurnAsync());
    }
#endif

    private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs args)
    {
        if (_network is { } network)
            PostObservation(() => network.Observe(HasConnection(args.NetworkAccess)));
    }

    private void PostObservation(Action action)
    {
        // OS events may race teardown. Never dispatch a stale observation to a new watcher.
        UiCallback.Run(UiOperation.Network, () =>
        {
            if (dispatcher.IsDispatchRequired)
                dispatcher.Dispatch(() => UiCallback.Run(UiOperation.Network, action));
            else action();
        });
    }
}
