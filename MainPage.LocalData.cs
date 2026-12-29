using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
    private async Task RetryAccountCleanupAsync()
    {
        try { await _actions.RetryCleanupAsync(_workspaceHomeViewModel.RemoveAliasAsync); }
        catch (Exception ex)
        {
            Log.Error($"Pending cleanup failed ({ex.GetType().Name})");
            if (!_refresh.Stopping)
                await DisplayAlertAsync(LocalizationManager.Text("account.remove.confirm_title"),
                    LocalizationManager.Text("settings.cleanup_failed"), LocalizationManager.Text("common.ok"));
        }
    }

#if MACCATALYST
    internal Task ResetLocalDataAsync() => MacCallback.RunAsync(ConfirmResetAsync);

    private async Task ConfirmResetAsync()
    {
        if (DocumentationPreview.Enabled || _macShutdown.Started || _refresh.Stopping) return;
        using var request = _refresh.Operations.TryBegin();
        if (request == null)
        {
            await DisplayAlertAsync(LocalizationManager.Text("settings.reset_data"),
                LocalizationManager.Text("settings.data_busy"), LocalizationManager.Text("common.ok"));
            return;
        }

#if MAC_PERSONAL
        int visit = TabContentHost.Visit;
        var blocked = await WithFeedbackAsync(Task.Run(() =>
        {
            try { StorageManager.Session.CheckResetDestination(); }
            catch (StorageConflictException) { return "settings.reset_storage_conflict"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "settings.reset_failed"; }
            return TerminalSessions.AnyBusy ? TerminalBusyException.MessageKey : null;
        }), "progress.storage");
        if (!request.Ready || visit != TabContentHost.Visit || CurrentTab != "Settings") return;
        if (blocked != null)
        {
            await ShowOperationErrorAsync(new(ErrorKey: blocked),
                LocalizationManager.Text("settings.reset_data"));
            return;
        }
#endif
        if (!await DisplayAlertAsync(LocalizationManager.Text("settings.reset_data"),
            LocalizationManager.Text("settings.reset_confirm"), LocalizationManager.Text("settings.reset_quit"),
            LocalizationManager.Text("common.cancel"))) return;

        if (!request.Ready) return;
        await _macShutdown.RunAsync(ResetAndStopAsync, QuitMacApp);
    }

    private async Task ResetAndStopAsync()
    {
        IsEnabled = false;
        try
        {
            await WithFeedbackAsync(MacLoginItem.SetEnabledAsync(false), "progress.updating");
            await StopRefreshAsync();
            await Task.Run(() =>
            {
#if MAC_PERSONAL
                StorageManager.Session.BeginReset();
#endif
                LocalAppData.Reset();
#if MAC_PERSONAL
                StorageManager.Session.ForgetAfterReset();
#endif
                ProtectedSecret.RemoveKeyAfterReset();
            });
        }
        catch (Exception ex)
        {
            Log.Error("Could not clear app data", ex);
            await DisplayAlertAsync(LocalizationManager.Text("settings.reset_data"),
                LocalizationManager.Text("settings.reset_failed"), LocalizationManager.Text("common.ok"));
        }
    }
#endif
}
