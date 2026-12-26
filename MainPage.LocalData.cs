using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
#if MACCATALYST
    private bool _resetPending;
#endif

    private AccountCleanup Cleanup => new(_tokenStorage, _workspaceHomeViewModel.RemoveAlias,
        _codexCli.DeleteLocalProfileAsync,
#if MACCATALYST
        AntigravityProfiles.Current.Remove);
#else
        _ => { }); // Windows has no per-account agy home.
#endif

    private async Task RemoveLocalAccountAsync(AccountCleanup.Target target, Func<Task> commit)
    {
        try { await Cleanup.RemoveAsync(target, commit); }
        catch (Exception ex)
        {
            Log.Error($"Local deletion failed ({ex.GetType().Name})");
            if (_isShuttingDown) return;
            bool retained = FindWorkspaceAccount(target.Provider, target.Id) != null;
            RenderWorkspaceOverview();
            await DisplayAlertAsync(LocalizationManager.Text("account.remove.confirm_title"),
                LocalizationManager.Text(retained ? "account.remove.save_failed" : "settings.cleanup_failed"),
                LocalizationManager.Text("common.ok"));
        }
    }

    private async Task RetryAccountCleanupAsync()
    {
        try { await Cleanup.RetryAsync(); }
        catch (Exception ex)
        {
            Log.Error($"Pending cleanup failed ({ex.GetType().Name})");
            if (!_isShuttingDown)
                await DisplayAlertAsync(LocalizationManager.Text("account.remove.confirm_title"),
                    LocalizationManager.Text("settings.cleanup_failed"), LocalizationManager.Text("common.ok"));
        }
    }

#if MACCATALYST
    internal async Task ResetLocalDataAsync()
    {
        if (_resetPending || _isShuttingDown) return;
        _resetPending = true;
        try
        {
            if (_isRemovingAccount || _loginCts is not null || _isCodexCliLoginRunning || !_accountsLoaded)
            {
                await DisplayAlertAsync(LocalizationManager.Text("settings.reset_data"),
                    LocalizationManager.Text("settings.data_busy"), LocalizationManager.Text("common.ok"));
                return;
            }

            if (!await DisplayAlertAsync(LocalizationManager.Text("settings.reset_data"),
                LocalizationManager.Text("settings.reset_confirm"), LocalizationManager.Text("settings.reset_quit"),
                LocalizationManager.Text("common.cancel"))) return;

            IsEnabled = false;
            try
            {
                MacLoginItem.SetEnabled(false);
                await StopRefreshAsync();
                await Task.Run(LocalAppData.Reset);
            }
            catch (Exception ex)
            {
                Log.Error("Could not clear app data", ex);
                await DisplayAlertAsync(LocalizationManager.Text("settings.reset_data"),
                    LocalizationManager.Text("settings.reset_failed"), LocalizationManager.Text("common.ok"));
            }
            QuitMacApp();
        }
        finally
        {
            _resetPending = false;
        }
    }
#endif
}
