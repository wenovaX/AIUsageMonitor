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
            _pagePlatform.OnRefreshStarted();
#if MAC_PERSONAL || WINDOWS_PROJECTS
            ResumeTerminals();
            if (TabContentHost.Content is Views.ProjectsTabView projects) projects.Reload();
#endif
            UpdateDisplayIndices();
            UpdateCodexDisplayIndices();
            RenderWorkspaceOverview();
            _pagePlatform.OnWorkspaceReady();
            _refresh.Configure(NotificationSettings.EnableBackgroundRefresh, NotificationSettings.RefreshIntervalMinutes,
                immediate: true);
            await ShowAccountRecoveryAsync();
        }
        catch (Exception ex) { Log.Error("Unable to initialize account refresh", ex); }
    }

    private bool _recoveryShown;

    private async Task ShowAccountRecoveryAsync()
    {
        if (_recoveryShown || !_refresh.Loaded || _refresh.Stopping || IsMenuOnly ||
            (!_accountManager.IsReadOnly && !_codexAccountManager.IsReadOnly)) return;
        _recoveryShown = true;
        var provider = (_accountManager.LoadFailed, _codexAccountManager.LoadFailed) switch
        {
            (true, false) => AiProvider.Antigravity.Label(),
            (false, true) => AiProvider.Codex.Label(),
            _ => $"{AiProvider.Antigravity.Label()} · {AiProvider.Codex.Label()}"
        };
        try
        {
            await DisplayAlertAsync(provider, LocalizationManager.Text("account.recovery"), LocalizationManager.Text("common.ok"));
        }
        catch (Exception ex) { Log.Error($"Account recovery notice unavailable ({ex.GetType().Name})"); }
    }

    private void OnPlatformWindowVisibilityChanged(object? sender, EventArgs e) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_refresh.Stopping) return;
            bool hidden = !_platformManager.Current.IsWindowVisible;
            _pagePlatform.SetWindowHidden(hidden);
            _refresh.OnWindowVisibilityChanged();
        });

    private void OnOfflineChanged(bool offline) =>
        _pagePlatform.SetOffline(TabContentHost?.Content as Views.WorkspaceHomeView, offline);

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
#if MAC_PERSONAL
        _settingsSaved = await settings && _workspaceHomeViewModel.ViewSaveSucceeded;
#endif
        if (!await settings) Log.Error("Settings changes were not saved before shutdown.");
    }
}
