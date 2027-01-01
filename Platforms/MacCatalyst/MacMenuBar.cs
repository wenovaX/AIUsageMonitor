using System.Runtime.InteropServices;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using Foundation;

namespace AIUsageMonitor;

public partial class MainPage
{
    private readonly MacShutdown _macShutdown = new();
    private IntPtr _menuLibrary;
    private NSObject? _menuOpeningObserver;
    private NSObject? _refreshObserver;
    private NSObject? _quitObserver;
    private NSObject? _toggleObserver;
    private NSObject? _hiddenObserver;
    private NSObject? _unhideObserver;
    private bool _menuOnly;

    private void InstallMenuBar()
    {
        if (_menuLibrary != IntPtr.Zero || DocumentationPreview.Enabled) return;
        var library = Path.Combine(NSBundle.MainBundle.BundlePath, "Contents", "Frameworks", "AIUsageMenu.dylib");
        if (!NativeLibrary.TryLoad(library, out _menuLibrary))
        {
            Log.Error("Could not load the AppKit menu library");
            return;
        }
        var center = NSNotificationCenter.DefaultCenter;
        // AppKit consumes the snapshot only in menuNeedsUpdate. Build it once on
        // opening instead of rebuilding every row at each account refresh phase.
        _menuOpeningObserver = center.AddObserver(new NSString("AIUsage.MenuOpening"), _ => MacCallback.Invoke(PublishMenu));
        _refreshObserver = center.AddObserver(new NSString("AIUsage.Refresh"), note => DispatchMenu(() =>
        {
            if (!_refresh.IsOffline)
                _ = MacCallback.RunAsync(() => !IsMenuOnly && ActiveWorkspace is { IsVisible: true, IsLoaded: true } home
                    ? home.RefreshAllAsync(RefreshSource.MenuBar) : RefreshWorkspaceAsync(RefreshTrace.Start(RefreshSource.MenuBar)));
        }));
        _quitObserver = center.AddObserver(new NSString("AIUsage.Quit"), note => DispatchMenu(() =>
        {
#if MAC_PERSONAL
            if (_movingStorage) return;
#endif
            _ = _macShutdown.RunAsync(StopRefreshAsync, QuitMacApp);
        }));
        _toggleObserver = center.AddObserver(new NSString("AIUsage.Toggle"), _ =>
            DispatchMenu(() => NotificationSettings.EnableBackgroundRefresh = !NotificationSettings.EnableBackgroundRefresh));
        // AppKit hides the application on close. Catalyst keeps the page loaded,
        // so tab lifecycle events alone cannot stop the hidden workspace.
        _hiddenObserver = center.AddObserver(new NSString("NSApplicationDidHideNotification"), _ => MacCallback.Invoke(() => SetMenuOnly(true)));
        _unhideObserver = center.AddObserver(new NSString("NSApplicationWillUnhideNotification"), _ => MacCallback.Invoke(() => SetMenuOnly(false)));
        ApplyDockPreference();
    }

    private void DispatchMenu(Action callback)
    {
        // Check again on the dispatcher: a reset can start while an action is queued.
        MacCallback.Invoke(() => Dispatcher.Dispatch(() =>
        {
            if (!_macShutdown.Started && !_refresh.Stopping) MacCallback.Invoke(callback);
        }));
    }

    private void SetMenuOnly(bool hidden)
    {
        if (_menuOnly == hidden || _refresh.Stopping) return;
        _menuOnly = hidden;
        _ = _codexCli.SetReuseEnabledAsync(!hidden);
        if (_tabContentCache.GetValueOrDefault("Workspace") is WorkspaceHomeView home)
            home.SetWindowHidden(hidden);
        if (hidden)
            _ = WorkspaceGaugeTile.ReleaseMistAsync();
        else
        {
            RenderWorkspaceOverview();
            _ = ShowAccountRecoveryAsync();
            if (_deferredTabPreparation is { } prepare)
            {
                _deferredTabPreparation = null;
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), prepare);
            }
        }
    }

    private void ApplyDockPreference()
    {
        if (_menuLibrary == IntPtr.Zero) return;
        using var value = NSNumber.FromBoolean(NotificationSettings.HideDockOnClose);
        NSNotificationCenter.DefaultCenter.PostNotificationName(new NSString("AIUsage.HideDockOnClose"), value);
    }

    private void QuitMacApp()
    {
        if (_menuLibrary != IntPtr.Zero)
        {
            try
            {
                NSNotificationCenter.DefaultCenter.PostNotificationName(new NSString("AIUsage.Stopped"), null);
                return;
            }
            catch (Exception ex) { Log.Error("AppKit shutdown notification failed", ex); }
        }
        Application.Current?.Quit();
    }

    private void RemoveMenuObservers()
    {
        _deferredTabPreparation = null;
        if (_menuOpeningObserver is not null) NSNotificationCenter.DefaultCenter.RemoveObserver(_menuOpeningObserver);
        _menuOpeningObserver = null;
        if (_refreshObserver is not null) NSNotificationCenter.DefaultCenter.RemoveObserver(_refreshObserver);
        if (_quitObserver is not null) NSNotificationCenter.DefaultCenter.RemoveObserver(_quitObserver);
        if (_toggleObserver is not null) NSNotificationCenter.DefaultCenter.RemoveObserver(_toggleObserver);
        _refreshObserver = _quitObserver = _toggleObserver = null;
        if (_hiddenObserver is not null) NSNotificationCenter.DefaultCenter.RemoveObserver(_hiddenObserver);
        if (_unhideObserver is not null) NSNotificationCenter.DefaultCenter.RemoveObserver(_unhideObserver);
        _hiddenObserver = _unhideObserver = null;
    }

    private void PublishMenu()
    {
        if (_menuLibrary == IntPtr.Zero) return;
        bool stopping = _macShutdown.Started || _refresh.Stopping;
        var refresh = LocalizationManager.Text("dashboard.refresh_all_tooltip");
        var lines = new List<string>
        {
            LocalizationManager.Text("tray.show_app"),
            stopping ? "-" + refresh : _refresh.IsOffline ? "-" + LocalizationManager.Text("workspace.offline") + " · " + refresh : "+" + refresh,
            (NotificationSettings.EnableBackgroundRefresh ? "+" : "-") +
                LocalizationManager.Text("settings.background_refresh") + "   ·   " + NotificationSettings.RefreshIntervalDisplay,
            LocalizationManager.Text("tray.exit_app")
        };
        if (!stopping)
        {
            try { AppendMenuAccounts(lines); }
            catch (Exception ex)
            {
                // Replace stale names even if an account cannot be projected.
                Log.Error("Menu snapshot unavailable", ex);
                lines.RemoveRange(4, lines.Count - 4);
                lines.Add(" " + LocalizationManager.Text("workspace.refresh_failed"));
            }
        }
        using var snapshot = NSArray.FromStrings(lines.ToArray());
        NSNotificationCenter.DefaultCenter.PostNotificationName(new NSString("AIUsage.Update"), snapshot);
    }

    private void AppendMenuAccounts(List<string> lines)
    {
        var now = DateTimeOffset.Now;
        foreach (var account in ReadProviderAccounts().Where(a => _directory.Registry.Supports(a.Provider)))
        {
            if (lines.Count > 4) lines.Add("");
            string name = IsAnonymousMode ? account.DisplayName : _workspaceHomeViewModel.ReadAlias(account) ?? account.DisplayName;
            var status = _refresh.IsPaused(new(account.Provider, account.Id)) ? LocalizationManager.Text("workspace.waiting_network")
                : account.IsRefreshing || account.IsRefreshQueued ? LocalizationManager.Text("workspace.refreshing")
                : account.HasError ? LocalizationManager.Text("workspace.refresh_failed")
                : account.LastUpdated?.ToString("HH:mm");
            QuotaDisplay.AppendMenuAccount(lines, account, name, status, now);
        }
        if (lines.Count == 4) lines.Add(" " + LocalizationManager.Text("workspace.accounts_empty"));
    }
}
