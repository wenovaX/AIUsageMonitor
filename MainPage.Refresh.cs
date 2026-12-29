using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
    private async void OnInitialLoad(object? sender, EventArgs e)
    {
        Loaded -= OnInitialLoad;
        try
        {
            await _refresh.StartAsync(RetryAccountCleanupAsync, new RefreshNetwork(Window, Dispatcher));
            if (_refresh.Stopping) return;
#if MACCATALYST
            InstallMenuBar();
#endif
            UpdateDisplayIndices();
            UpdateCodexDisplayIndices();
            RenderWorkspaceOverview();
#if MACCATALYST
            EnableLazySettings();
#endif
            _refresh.Configure(NotificationSettings.EnableBackgroundRefresh, NotificationSettings.RefreshIntervalMinutes,
                immediate: true);
        }
        catch (Exception ex) { Log.Error("Unable to initialize account refresh", ex); }
    }

    private void OnPlatformWindowVisibilityChanged(object? sender, EventArgs e) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_refresh.Stopping) return;
            bool hidden = !_platformManager.Current.IsWindowVisible;
#if WINDOWS
            if (_tabContentCache.TryGetValue("Workspace", out var view) && view is Views.WorkspaceHomeView home)
                home.SetWindowHidden(hidden);
#endif
            _refresh.SetWindowHidden(hidden);
        });

    private void OnOfflineChanged(bool offline)
    {
#if WINDOWS
        SessionLog.Record(offline ? SessionEvent.NetworkOffline : SessionEvent.NetworkRestored);
#endif
        if (TabContentHost?.Content is Views.WorkspaceHomeView home)
            home.SetOffline(offline);
#if MACCATALYST
        Foundation.NSNotificationCenter.DefaultCenter.PostNotificationName(new Foundation.NSString("AIUsage.NetworkChanged"), null);
#endif
    }

    // A network pause must not hold the login dialog or prevent removal.
    private void QueueInitialRefresh(AiProvider provider, IRefreshableAccount account) =>
        _ = _refresh.RefreshAsync(provider, account, RefreshPriority.Manual);

    private async void OnRefreshSaveFailed(AiProvider provider)
    {
        if (_refresh.Stopping || Window is null) return;
        try
        {
            await DisplayAlertAsync(provider.Label(), LocalizationManager.Text("account.save_failed"),
                LocalizationManager.Text("common.ok"));
        }
        catch (Exception ex) { Log.Error("Account save warning unavailable", ex); }
    }

    private Task StopRefreshAsync()
    {
        Loaded -= OnInitialLoad;
        return _refresh.StopAsync(_accountDigestCoordinator.StopAsync, FlushSettingsAsync);
    }

    private async Task FlushSettingsAsync()
    {
        var settings = _notificationService.FlushAsync();
        await Task.WhenAll(_workspaceHomeViewModel.PendingViewSave, settings);
        if (!await settings) Log.Error("Settings changes were not saved before shutdown.");
    }
}
