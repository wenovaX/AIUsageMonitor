using AIUsageMonitor.Localization;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class SettingsTabView
{
    private sealed class SettingsViewPlatform(SettingsTabView view) : ISettingsViewPlatform
    {
        public void Configure() => view.ConfigureMacSettings();

        public async Task OpenDataAsync()
        {
            try { await LocalAppData.ShowInFinderAsync(); }
            catch (Exception ex)
            {
                Log.Error($"Unable to open app data ({ex.GetType().Name})");
                if (view.BindingContext is MainPage owner)
                    await owner.DisplayAlertAsync(LocalizationManager.Text("errors.open_folder_failed_title"),
                        LocalizationManager.Text("settings.storage_unavailable"), LocalizationManager.Text("common.ok"));
            }
        }

        public async Task ResetDataAsync()
        {
            if (view.BindingContext is MainPage owner) await owner.ResetLocalDataAsync();
        }

#if MAC_PERSONAL
        public void ApplyTheme()
        {
            if (!view.StorageRow.IsVisible) return;
            ApplySelection(view.StorageDefault, StorageManager.Mode == StorageMode.Default);
            ApplySelection(view.StoragePortable, StorageManager.Mode == StorageMode.Portable);
            ApplySelection(view.StorageCustom, StorageManager.Mode == StorageMode.Custom);
        }
#endif
    }

    private bool _updatingLoginItem;
    private Window? _settingsWindow;
    private int _loginRead;
    private long _loginValidUntil;
    private bool _loginPending;
    private bool _changingLoginItem;

    // Lay out only the existing scroll content. Keep the tab hidden so
    // activation, CLI checks and the deferred lower controls stay lazy.
    internal void PrepareViewport(double width, double height)
    {
        if (width <= 0 || height <= 0 || Content is not IView viewport) return;
        ApplyTheme();
        viewport.Measure(width, height);
        viewport.Arrange(new Rect(0, 0, width, height));
    }

    private void ConfigureMacSettings()
    {
        LoginItemSwitch.IsEnabled = false;
        LoginItemDetail.Text = LocalizationManager.Text("settings.login_detail");
        SyncLoginItem();
        // Don't mount an offscreen form just because Settings was visited.
        // A tall window, scrolling, keyboard focus and VoiceOver all need a
        // path to the lower controls. Keep them once created to retain edits.
        var scroll = (ScrollView)Content;
        void ExpandIfNeeded(bool navigating)
        {
            if (AdditionalSettings.Expanded || !IsLoaded || !IsVisible) return;
            if (navigating || UIKit.UIAccessibility.IsVoiceOverRunning ||
                scroll.ContentSize.Height <= scroll.Height + scroll.Padding.VerticalThickness)
                AdditionalSettings.Expanded = true;
        }
        scroll.Scrolled += (_, e) => { if (e.ScrollY > 0) ExpandIfNeeded(true); };
        scroll.SizeChanged += (_, _) =>
        {
            if (IsVisible && !AdditionalSettings.Expanded)
                Dispatcher.Dispatch(() => ExpandIfNeeded(false));
        };
        AntigravityCliCheckButton.Focused += (_, _) => ExpandIfNeeded(true);
        StorageDefault.Focused += (_, _) => ExpandIfNeeded(true);

        int visit = 0;
        TabShown += (_, _) =>
        {
            ApplyTheme();
            // The status row already shows a checking message. Allow the first
            // layout to present before launching a process or inflating the form.
            int current = ++visit;
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(48), async () =>
            {
                if (visit != current || !IsLoaded || !IsVisible) return;
                ExpandIfNeeded(false);
                if (AntigravityCliRow.IsVisible) await UpdateAntigravityCliStatusAsync();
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
#if MAC_PERSONAL
        if (!DocumentationPreview.Enabled)
        {
            StorageRow.IsVisible = true;
            StorageDetail.Text = MainPage.StorageDescription(StorageManager.Mode);
            StorageDefault.Clicked += async (_, _) => await SelectStorageAsync(StorageMode.Default);
            StoragePortable.Clicked += async (_, _) => await SelectStorageAsync(StorageMode.Portable);
            StorageCustom.Clicked += async (_, _) => await SelectStorageAsync(StorageMode.Custom);
        }
#endif
    }

#if MAC_PERSONAL
    private async Task SelectStorageAsync(StorageMode mode)
    {
        if (!IsLoaded || !IsVisible || !StorageRow.IsEnabled || BindingContext is not MainPage owner ||
            mode == StorageManager.Mode && mode != StorageMode.Custom) return;

        // Keep the current mode selected until the next launch opens the destination.
        StorageRow.IsEnabled = false;
        try { await owner.ChooseStorageAsync(mode); }
        finally { StorageRow.IsEnabled = true; }
    }
#endif

    private void OnWindowActivated(object? sender, EventArgs args) => SyncLoginItem(force: true);

    // SMAppService.status waits for a synchronous system service reply. Keep
    // the last known value visible and discard replies superseded by a toggle.
    private async void SyncLoginItem(bool force = false)
    {
        if (_changingLoginItem || (!force && (_loginPending || Environment.TickCount64 < _loginValidUntil))) return;
        int read = ++_loginRead;
        _loginPending = true;
        try
        {
            var status = await Task.Run(() => MacLoginItem.Current);
            if (read != _loginRead) return;
            _loginValidUntil = Environment.TickCount64 + 30_000;
            _updatingLoginItem = true;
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
        catch (Exception ex)
        {
            if (read != _loginRead) return;
            _loginValidUntil = 0;
            LoginItemSwitch.IsEnabled = false;
            LoginItemDetail.Text = LocalizationManager.Text("settings.login_read_failed");
            Log.Error($"Login item status unavailable ({ex.GetType().Name})");
        }
        finally
        {
            if (read == _loginRead) _loginPending = _updatingLoginItem = false;
        }
    }

    private async void OnLoginItemToggled(object? sender, ToggledEventArgs args)
    {
        if (_updatingLoginItem || !IsLoaded || !IsVisible) return;
        if (_changingLoginItem) return;
        ++_loginRead;
        _changingLoginItem = true;
        LoginItemSwitch.IsEnabled = false;
        LoginItemDetail.Text = LocalizationManager.Text("progress.updating");
        try { await MacLoginItem.SetEnabledAsync(args.Value); }
        catch (Exception ex)
        {
            if (BindingContext is MainPage owner)
                await owner.DisplayAlertAsync(LocalizationManager.Text("settings.login_failed"),
                    ex.Message, LocalizationManager.Text("common.ok"));
        }
        finally
        {
            _changingLoginItem = false;
            SyncLoginItem(force: true);
        }
    }
}
