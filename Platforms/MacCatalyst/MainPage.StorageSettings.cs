#if MAC_PERSONAL
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
    internal static string StorageDescription(StorageMode mode) => LocalizationManager.Text(mode switch
    {
        StorageMode.Default => "settings.storage_default_detail",
        StorageMode.Portable => "settings.storage_portable_detail",
        StorageMode.Custom => "settings.storage_custom_detail",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    });

    internal async Task ChooseStorageAsync(StorageMode mode)
    {
        if (DocumentationPreview.Enabled || _refresh.Stopping) return;
        var title = LocalizationManager.Text("settings.storage_title");
        string? parent = null;
        try
        {
            using (var prompt = _refresh.Operations.TryBegin())
            {
                int visit = TabContentHost.Visit;
                bool busy = prompt == null || await WithFeedbackAsync(Task.Run(() => TerminalSessions.AnyBusy), "progress.storage");
                if (_refresh.Stopping || visit != TabContentHost.Visit || CurrentTab != "Settings" || prompt is { Ready: false }) return;
                if (prompt == null || busy)
                {
                    await DisplayAlertAsync(title, LocalizationManager.Text("settings.storage_busy"),
                        LocalizationManager.Text("common.ok"));
                    return;
                }
                if (mode == StorageMode.Custom)
                {
                    parent = await PickMacFolderAsync("settings.storage_pick");
                    if (parent == null || !prompt.Ready) return;
                }
                var target = StorageManager.GetUserDataDirectory(mode, parent);
                if (mode == StorageManager.Mode && target == StorageManager.UserDataDirectory) return;
                var location = IsAnonymousMode ? StorageDescription(mode) : target;
                if (!await DisplayAlertAsync(title, LocalizationManager.Format("settings.storage_confirm", location),
                    LocalizationManager.Text("settings.storage_move"), LocalizationManager.Text("common.cancel")) ||
                    !prompt.Ready) return;
            }
            await ChangeStorageAsync(mode, parent);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error($"Storage selection failed ({ex.GetType().Name})");
            if (!_refresh.Stopping)
                await DisplayAlertAsync(title, LocalizationManager.Text("settings.storage_failed"),
                    LocalizationManager.Text("common.ok"));
        }
    }
}
#endif
