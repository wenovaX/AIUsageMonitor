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
            Dispatcher.Dispatch(async () => await RefreshAllAsync(RefreshPriority.Manual)));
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
        if (_menuOnly == hidden || _isShuttingDown) return;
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
        if (_menuLibrary == IntPtr.Zero || _isShuttingDown) return;
        var lines = new List<string>
        {
            LocalizationManager.Text("tray.show_app"),
            LocalizationManager.Text("dashboard.refresh_all_tooltip"),
            (NotificationSettings.EnableBackgroundRefresh ? "+" : "-") +
                LocalizationManager.Text("settings.background_refresh") + "   ·   " + NotificationSettings.RefreshIntervalDisplay,
            LocalizationManager.Text("tray.exit_app")
        };
        var now = DateTimeOffset.Now;
        foreach (var account in ReadProviderAccounts().Where(a => ProviderAvailability.Supports(a.Provider)))
        {
            if (lines.Count > 4) lines.Add("");
            string name = IsAnonymousMode ? account.DisplayName : _workspaceHomeViewModel.ReadAlias(account) ?? account.DisplayName;
            var status = account.IsRefreshing || account.IsRefreshQueued ? LocalizationManager.Text("workspace.refreshing")
                : account.HasError ? LocalizationManager.Text("workspace.refresh_failed")
                : account.LastUpdated?.ToString("HH:mm");
            var title = string.Join("   ·   ", new[] { account.Provider.Label(), name, account.PlanDisplay, status }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            lines.Add("#" + title);
            if (account.Quotas.Count == 0)
                lines.Add(" " + LocalizationManager.Text(account.Provider == AiProvider.Antigravity &&
                    !AntigravityProfiles.Current.IsLinked(account.Id) ? "workspace.agy_required" : "workspace.no_snapshot"));
            var families = account.Provider == AiProvider.Antigravity
                ? account.Quotas.ToLookup(q => q.Scope) : null;
            foreach (var quota in account.Quotas)
            {
                var scope = WorkspaceGaugeTile.ScopeLabel(quota);
                var period = QuotaDisplay.Period(quota);
                if (families != null && quota.WindowDurationSeconds.HasValue) period = $"{scope} · {period}";
                // Antigravity has independent model families. Only compare limits in this family.
                var windows = families?[quota.Scope] ?? account.Quotas;
                string countdown = QuotaDisplay.Countdown(account, windows, quota, now);
                string remaining = WorkspaceGaugeTile.RemainingLabel(quota, account.HasError, windows);
                lines.Add($"={period}\t{countdown}\t{remaining}");
            }
        }
        if (lines.Count == 4) lines.Add(" " + LocalizationManager.Text("workspace.accounts_empty"));
        using var snapshot = NSArray.FromStrings(lines.ToArray());
        NSNotificationCenter.DefaultCenter.PostNotificationName(new NSString("AIUsage.Update"), snapshot);
    }
}
