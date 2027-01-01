using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
    internal async Task ConnectGoogleMetadataAsync(string id)
    {
        using var request = _refresh.Operations.TryBegin();
        if (request == null || _directory.Find(AiProvider.Antigravity, id) is not CloudAccount account) return;
        bool sessionOnly = _actions.GoogleSessionOnly;
        if (!await ConfirmBrowserLoginAsync("Google", sessionOnly ? "login.google_session_detail" : "login.browser_confirm_detail")
            || !request.Ready) return;

        BeginLoginWait(account);
        AccountResult? result;
        try
        {
            result = await _actions.ConnectMetadataAsync(request, account, linked =>
            {
                _providerSnapshots.Invalidate(linked);
                UpdateWorkspaceOverview();
            });
        }
        finally { IsLoginWaiting = false; }
        if (_refresh.Stopping || result == null) return;
        _providerSnapshots.Invalidate(account);
        RenderWorkspaceOverview();
        if (ReferenceEquals(result.Account, account) && result.ErrorKey == null)
        {
            ShowLoginNotice(AiProvider.Antigravity, sessionOnly ? "login.google_session_connected" : "login.connected");
            // The exclusive login has finished. Use the normal verified CLI queue
            // so a missing optional balance never delays or rolls back sign-in.
            if (GoogleRadarService.NeedsCreditsAfterLink(account))
                QueueInitialRefresh(AiProvider.Antigravity, account);
        }
        await ShowOperationErrorAsync(result, LocalizationManager.Text("workspace.agy_metadata"));
    }
}
