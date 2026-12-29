using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
    internal async Task ConnectAgyAsync(string? id = null, bool browserConfirmed = false)
    {
        using var request = _refresh.Operations.TryBegin();
        if (request == null) return;
        var account = id == null ? null : _directory.Find(AiProvider.Antigravity, id) as CloudAccount;
        if (id != null && account == null) return;
        if (!_actions.AgyInstalled)
        {
            if (await DisplayAlertAsync(LocalizationManager.Text("settings.agy_missing"),
                LocalizationManager.Text("errors.agy_install"), LocalizationManager.Text("settings.agy_install_guide"),
                LocalizationManager.Text("common.cancel")) && request.Ready)
                await Launcher.Default.OpenAsync(AntigravityCliStatus.InstallGuide);
            return;
        }
        if (!browserConfirmed)
        {
            var detail = account == null ? LocalizationManager.Text("login.agy_add")
                : LocalizationManager.Format("login.agy_detail", IsAnonymousMode ? account.DisplayName : account.email);
            if (!await DisplayAlertAsync(LocalizationManager.Text("workspace.agy_link"), detail,
                LocalizationManager.Text("login.open_browser"), LocalizationManager.Text("common.cancel"))) return;
        }

        if (!request.Ready) return;
        IsLoginWaiting = true;
        var result = await _actions.ConnectAgyAsync(request, account, IsAnonymousMode, OnAgyVerified);
        IsLoginWaiting = false;
        if (_refresh.Stopping || result == null) return;
        if (result.Account != null)
        {
            _providerSnapshots.Invalidate(result.Account);
            NotifyStatsChanged();
            RenderWorkspaceOverview();
        }
        await ShowOperationErrorAsync(result, LocalizationManager.Text("workspace.agy_link"));
    }

    private void OnAgyVerified(CloudAccount account)
    {
        IsLoginWaiting = false;
        UpdateDisplayIndices();
        _providerSnapshots.Invalidate(account);
        RenderWorkspaceOverview();
        ShowLoginNotice(AiProvider.Antigravity, "login.agy_verified");
        // Catalyst may report IsActivated while the browser is frontmost.
        if (!_menuOnly)
            Foundation.NSNotificationCenter.DefaultCenter.PostNotificationName(
                new Foundation.NSString("AIUsage.LoginVerified"), null);
    }

    internal async Task ConnectGoogleMetadataAsync(string id)
    {
        using var request = _refresh.Operations.TryBegin();
        if (request == null || _directory.Find(AiProvider.Antigravity, id) is not CloudAccount account) return;
        bool sessionOnly = _actions.GoogleSessionOnly;
        if (!await ConfirmBrowserLoginAsync("Google", sessionOnly ? "login.google_session_detail" : "login.browser_confirm_detail")
            || !request.Ready) return;

        IsLoginWaiting = true;
        var result = await _actions.ConnectMetadataAsync(request, account, linked =>
        {
            _providerSnapshots.Invalidate(linked);
            UpdateWorkspaceOverview();
        });
        IsLoginWaiting = false;
        if (_refresh.Stopping || result == null) return;
        _providerSnapshots.Invalidate(account);
        RenderWorkspaceOverview();
        if (result.Account != null)
            ShowLoginNotice(AiProvider.Antigravity, sessionOnly ? "login.google_session_connected" : "login.connected");
        await ShowOperationErrorAsync(result, LocalizationManager.Text("workspace.agy_metadata"));
    }
}
