using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class SettingsTabView
{
    private bool _updatingLoginItem;
    private Window? _settingsWindow;

    private void ConfigureMacSettings()
    {
        TabShown += (_, _) =>
        {
            // Let the visible controls render before attaching the lower sections.
            if (!AdditionalSettings.Expanded)
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), () =>
                {
                    if (IsLoaded && IsVisible) AdditionalSettings.Expanded = true;
                });
            _settingsWindow = Window;
            if (_settingsWindow is not null) _settingsWindow.Activated += OnWindowActivated;
            SyncLoginItem();
        };
        TabHidden += (_, _) =>
        {
            if (_settingsWindow is not null) _settingsWindow.Activated -= OnWindowActivated;
            _settingsWindow = null;
        };
        LoginItemSwitch.Toggled += OnLoginItemToggled;
        LoginItemSettings.Clicked += (_, _) => MacLoginItem.OpenSettings();
    }

    private void OnWindowActivated(object? sender, EventArgs args) => SyncLoginItem();

    private void SyncLoginItem()
    {
        _updatingLoginItem = true;
        try
        {
            var status = MacLoginItem.Current;
            LoginItemSwitch.IsEnabled = status != MacLoginItem.State.Unsupported;
            LoginItemSwitch.IsToggled = status == MacLoginItem.State.Enabled;
            LoginItemSettings.IsVisible = status == MacLoginItem.State.ApprovalRequired;
            LoginItemDetail.Text = LocalizationManager.Text(status switch
            {
                MacLoginItem.State.Unsupported => "settings.login_unsupported",
                MacLoginItem.State.ApprovalRequired => "settings.login_approval",
                _ => "settings.login_detail"
            });
        }
        finally { _updatingLoginItem = false; }
    }

    private async void OnLoginItemToggled(object? sender, ToggledEventArgs args)
    {
        if (_updatingLoginItem || !IsLoaded || !IsVisible) return;
        try { MacLoginItem.SetEnabled(args.Value); }
        catch (Exception ex)
        {
            if (BindingContext is MainPage owner)
                await owner.DisplayAlertAsync(LocalizationManager.Text("settings.login_failed"),
                    ex.Message, LocalizationManager.Text("common.ok"));
        }
        finally { SyncLoginItem(); }
    }
}
