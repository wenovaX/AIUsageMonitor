#if MAC_PERSONAL
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
    private bool _movingStorage;
    private bool _settingsSaved;

    private async Task ChangeStorageAsync(StorageMode mode, string? parent)
    {
        var destination = new StorageLocation(mode, parent);
        Task Alert(string key) => DisplayAlertAsync(LocalizationManager.Text("settings.storage_title"),
            LocalizationManager.Text(key), LocalizationManager.Text("common.ok"));

        if (_movingStorage || _macShutdown.Started || _refresh.Stopping) return;
        using var request = _refresh.Operations.TryBegin();
        int visit = TabContentHost.Visit;
        bool busy = request == null || await WithFeedbackAsync(Task.Run(() => TerminalSessions.AnyBusy), "progress.storage");
        if (_refresh.Stopping || visit != TabContentHost.Visit || CurrentTab != "Settings" || request is { Ready: false }) return;
        if (request == null || busy)
        {
            await Alert("settings.storage_busy");
            return;
        }

        _movingStorage = true;
        var label = new Label { Text = LocalizationManager.Text("settings.storage_moving"), FontSize = 15 };
        label.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        var panel = new Grid
        {
            Children = { new VerticalStackLayout
            {
                HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center, Spacing = 14,
                Children = { new ActivityIndicator { IsRunning = true }, label }
            } }
        };
        panel.SetDynamicResource(BackgroundColorProperty, "Canvas");
        Grid.SetColumnSpan(panel, 2);
        WorkspaceRoot.Children.Add(panel);
        WorkspaceRoot.IsEnabled = false;
        bool moved = false;
        try
        {
            await Task.Run(() => StorageManager.Session.Preflight(destination));
            if (!request.Ready) return;
            await StopRefreshAsync();
            if (!_settingsSaved || !_refresh.FinalSaveSucceeded) throw new IOException();
            var cleaned = await Task.Run(() => StorageManager.Session.Move(destination));
            moved = true;
            if (!cleaned) await Alert("settings.storage_cleanup");
        }
        catch (Exception ex)
        {
            Log.Error($"Storage move failed ({ex.GetType().Name})");
            await Alert(ex switch
            {
                StorageConflictException => "settings.storage_conflict",
                StorageBusyException => "settings.storage_busy",
                _ => "settings.storage_failed"
            });
        }
        finally
        {
            if (_refresh.Stopping)
            {
                await _macShutdown.RunAsync(async () =>
                {
                    if (!await StorageManager.RestartAsync() && moved) await Alert("settings.storage_restart");
                }, QuitMacApp);
            }
            else
            {
                WorkspaceRoot.Children.Remove(panel);
                WorkspaceRoot.IsEnabled = true;
                _movingStorage = false;
            }
        }
    }
}
#endif
