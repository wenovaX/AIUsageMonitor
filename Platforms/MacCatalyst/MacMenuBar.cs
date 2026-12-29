using System.Runtime.InteropServices;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using Foundation;

namespace AIUsageMonitor;

public partial class MainPage
{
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
        _menuOpeningObserver = center.AddObserver(new NSString("AIUsage.MenuOpening"), _ => PublishMenu());
        _refreshObserver = center.AddObserver(new NSString("AIUsage.Refresh"), _ =>
            Dispatcher.Dispatch(async () =>
            {
                if (!_refresh.IsOffline) await _refresh.RefreshAllAsync(RefreshPriority.Manual);
            }));
        _quitObserver = center.AddObserver(new NSString("AIUsage.Quit"), _ =>
            Dispatcher.Dispatch(async () =>
            {
                try { await StopRefreshAsync(); }
                finally { QuitMacApp(); }
            }));
        _toggleObserver = center.AddObserver(new NSString("AIUsage.Toggle"), _ =>
            Dispatcher.Dispatch(() => NotificationSettings.EnableBackgroundRefresh = !NotificationSettings.EnableBackgroundRefresh));
        // AppKit hides the application on close. Catalyst keeps the page loaded,
        // so tab lifecycle events alone cannot stop the hidden workspace.
        _hiddenObserver = center.AddObserver(new NSString("NSApplicationDidHideNotification"), _ => SetMenuOnly(true));
        _unhideObserver = center.AddObserver(new NSString("NSApplicationWillUnhideNotification"), _ => SetMenuOnly(false));
        ApplyDockPreference();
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
            if (_deferredSettingsPreparation is { } prepare)
            {
                _deferredSettingsPreparation = null;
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
        if (_menuLibrary == IntPtr.Zero)
            Application.Current?.Quit();
        else
            NSNotificationCenter.DefaultCenter.PostNotificationName(new NSString("AIUsage.Stopped"), null);
    }

    private void RemoveMenuObservers()
    {
        _deferredSettingsPreparation = null;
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
        if (_menuLibrary == IntPtr.Zero || _refresh.Stopping) return;
        var refresh = LocalizationManager.Text("dashboard.refresh_all_tooltip");
        var lines = new List<string>
        {
            LocalizationManager.Text("tray.show_app"),
            _refresh.IsOffline ? "-" + LocalizationManager.Text("workspace.offline") + " · " + refresh : "+" + refresh,
            (NotificationSettings.EnableBackgroundRefresh ? "+" : "-") +
                LocalizationManager.Text("settings.background_refresh") + "   ·   " + NotificationSettings.RefreshIntervalDisplay,
            LocalizationManager.Text("tray.exit_app")
        };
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
        using var snapshot = NSArray.FromStrings(lines.ToArray());
        NSNotificationCenter.DefaultCenter.PostNotificationName(new NSString("AIUsage.Update"), snapshot);
    }
}
