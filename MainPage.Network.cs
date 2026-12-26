using AIUsageMonitor.Services;
using Microsoft.Maui.Networking;

namespace AIUsageMonitor;

public partial class MainPage
{
    private NetworkWatcher? _network;
    private Microsoft.Maui.Controls.Window? _networkWindow;
    private IConnectivity? _connectivity;

    private static bool HasConnection(NetworkAccess access) =>
        access is NetworkAccess.Internet or NetworkAccess.Unknown;

    private static bool ReadConnection()
    {
        try { return HasConnection(Connectivity.Current.NetworkAccess); }
        catch (Exception) { return true; } // Unsupported status must not disable refresh.
    }

    private void StartNetworkWatcher()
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
            (delay, action) => Dispatcher.DispatchDelayed(delay, action), OnOfflineChanged);
        _networkWindow = Window;
        if (_networkWindow != null)
        {
            _networkWindow.Resumed += CheckConnection;
            _networkWindow.Activated += CheckConnection;
        }
#if WINDOWS
        try { Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged; }
        catch (InvalidOperationException ex) { Log.Error("Power notifications unavailable", ex); }
#endif
        _network.Check();
    }

    private void StopNetworkWatcher()
    {
        if (_network == null) return;
        _network.Stop();
        _network = null;
        if (_connectivity != null) _connectivity.ConnectivityChanged -= OnConnectivityChanged;
        _connectivity = null;
#if WINDOWS
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
#endif
        if (_networkWindow == null) return;
        _networkWindow.Resumed -= CheckConnection;
        _networkWindow.Activated -= CheckConnection;
        _networkWindow = null;
    }

    private void CheckConnection(object? sender, EventArgs args) => _network?.Check();

#if WINDOWS
    private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs args)
    {
        if (args.Mode == Microsoft.Win32.PowerModes.Resume)
            MainThread.BeginInvokeOnMainThread(() => _network?.Check());
    }
#endif

    private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs args) =>
        MainThread.BeginInvokeOnMainThread(() => _network?.Observe(HasConnection(args.NetworkAccess)));

    private void OnOfflineChanged(bool offline)
    {
        if (_isShuttingDown) return;
#if WINDOWS
        SessionLog.Record(offline ? SessionEvent.NetworkOffline : SessionEvent.NetworkRestored);
#endif
        if (TabContentHost?.Content is Views.WorkspaceHomeView home)
            home.SetOffline(offline);
        _refreshCoordinator.SetOffline(offline);
        // A paused queue may stay nonempty for hours. Persist already completed work.
        if (offline)
            foreach (var provider in _dirtyRefreshProviders.ToArray()) SaveRefreshedProvider(provider);
    }
}
