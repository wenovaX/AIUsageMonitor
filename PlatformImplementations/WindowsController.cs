using System.IO;
using System.Windows.Input;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using H.NotifyIcon;
using H.NotifyIcon.Core;
#if WINDOWS
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Maui.Platform;
using WinRT.Interop;
#endif

namespace AIUsageMonitor.PlatformImplementations;

public class WindowsController : BasePlatformController
{
    private bool _isExiting;
    private bool _canCloseWindow;
    private bool _isTrayIconInitialized;
    private bool _isResizeMoveActive;

#if WINDOWS
    private TaskbarIcon? _trayIcon;
    private (bool DarkInk, int Size)? _trayAppearance;
    private WindowsTrayMenu? _trayMenu;
    private Microsoft.UI.Xaml.Window? _platformWindow;
    private AppWindow? _appWindow;
    private IntPtr _windowHandle;
    private SubclassProc? _subclassProc;
#endif

    public override bool SupportsTray => true;
    public override bool IsWindowResizeInProgress => _isResizeMoveActive;

    public override bool IsWindowVisible
    {
        get
        {
#if WINDOWS
            if (_isExiting)
                return false;

            return _platformWindow?.AppWindow.IsVisible ?? true;
#else
            return true;
#endif
        }
    }

    public override void Initialize(Microsoft.Maui.Controls.Window window)
    {
        base.Initialize(window);

#if WINDOWS
        window.Width = DocumentationPreview.Enabled ? 1120 : Preferences.Default.Get("WindowWidth", 1130.0);
        window.Height = DocumentationPreview.Enabled ? 809 : Preferences.Default.Get("WindowHeight", 900.0);
        window.MinimumWidth = 850;
        window.MinimumHeight = 700;
        window.Title = AppBrand.Name;

        // MAUI draws the title area, while AppWindow draws the caption buttons.
        var titleBar = new Microsoft.Maui.Controls.TitleBar { Title = window.Title, HeightRequest = 32 };
        titleBar.SetDynamicResource(VisualElement.BackgroundColorProperty, "WorkspaceRail");
        titleBar.SetDynamicResource(Microsoft.Maui.Controls.TitleBar.ForegroundColorProperty, "TextPrimary");
        window.TitleBar = titleBar;

        var app = Microsoft.Maui.Controls.Application.Current;
        if (app is not null)
            app.RequestedThemeChanged += OnRequestedThemeChanged;
        window.Destroying += (_, _) =>
        {
            SessionLog.Record(SessionEvent.WindowDestroyed);
            if (app is not null)
                app.RequestedThemeChanged -= OnRequestedThemeChanged;
            try
            {
                if (!DocumentationPreview.Enabled)
                {
                    Preferences.Default.Set("WindowWidth", window.Width);
                    Preferences.Default.Set("WindowHeight", window.Height);
                }
                PrepareForShutdown();
            }
            catch (Exception ex)
            {
                SessionLog.Record(SessionEvent.ShutdownFailed, ex);
            }
        };

        window.HandlerChanged += OnWindowHandlerChanged;
        window.Activated += OnInitialActivation;
#endif
    }

    public override void ConfigureTrayIcon(object trayIcon, ICommand showCommand, ICommand exitCommand, ICommand activateCommand)
    {
#if WINDOWS
        if (trayIcon is not WindowsTrayMenu menu) return;

        _trayMenu?.Detach();
        _trayMenu = menu;
        _trayIcon = menu.Icon;
        _trayIcon.DoubleClickCommand = activateCommand;
        _trayIcon.LeftClickCommand = activateCommand;
        menu.Attach(showCommand, exitCommand);
        EnsureTrayIconInitialized();
#endif
    }

    public override void ShowMainWindow()
    {
#if WINDOWS
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_isExiting)
                return;

            try
            {
                if (_appWindow?.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
                    presenter.Restore(true);
                _appWindow?.Show(true);
                _appWindow?.MoveInZOrderAtTop();
                _platformWindow?.Activate();
                if (_windowHandle != IntPtr.Zero) SetForegroundWindow(_windowHandle);
                RaiseWindowVisibilityChanged();
            }
            catch (Exception ex) { SessionLog.Record(SessionEvent.UiCallbackFailed, ex, operation: UiOperation.Activation); }
        });
#endif
    }

    public override void ExitApplication() => ExitApplication(SessionEvent.TrayExit);

    private void ExitApplication(SessionEvent reason)
    {
        if (_isExiting)
            return;

        _isExiting = true;
        SessionLog.Record(reason);
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                await RaiseExitingAsync();
#if WINDOWS
                PrepareForShutdown();
#endif
            }
            catch (Exception ex)
            {
                SessionLog.Record(SessionEvent.ShutdownFailed, ex);
            }
            try
            {
                _canCloseWindow = true;
                Microsoft.Maui.Controls.Application.Current?.Quit();
            }
            catch (Exception ex) { SessionLog.Record(SessionEvent.ShutdownFailed, ex); }
        });
    }

    public override bool GetMinimizeToTray() => Preferences.Default.Get("MinimizeToTray", true);

    public override void SetMinimizeToTray(bool value) => Preferences.Default.Set("MinimizeToTray", value);

    public override bool GetRememberCloseChoice() => Preferences.Default.Get("RememberCloseChoice", false);

    public override void SetRememberCloseChoice(bool value) => Preferences.Default.Set("RememberCloseChoice", value);

#if WINDOWS
    [DllImport("user32.dll")]
    internal static extern bool SetForegroundWindow(IntPtr window);

    private void OnWindowHandlerChanged(object? sender, EventArgs e)
    {
        if (_isExiting)
            return;

        if (MainWindow?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window window)
            return;

        _platformWindow = window;

        _windowHandle = WindowNative.GetWindowHandle(window);
        EnsureResizeSubclass();

        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_windowHandle);
        var appWindow = AppWindow.GetFromWindowId(windowId);
        _appWindow = appWindow;
        FitWindowToDisplay();
        ApplyTitleBarTheme();

        appWindow.Closing -= OnAppWindowClosing;
        appWindow.Closing += OnAppWindowClosing;
        SingleInstance.Listen(ShowMainWindow);
        SessionLog.Record(SessionEvent.WindowReady);

        EnsureTrayIconInitialized();
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private void OnInitialActivation(object? sender, EventArgs e)
    {
        if (MainWindow is { } window)
            window.Activated -= OnInitialActivation;
        // MAUI can apply stored bounds after the handler is attached.
        _platformWindow?.DispatcherQueue.TryEnqueue(FitWindowToDisplay);
    }

    private void FitWindowToDisplay()
    {
        if (_isExiting || MainWindow is not { } window || _appWindow is not { } appWindow)
            return;
        try
        {
            var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Nearest)?.WorkArea;
            var dpi = GetDpiForWindow(_windowHandle);
            if (area is not { Width: > 0, Height: > 0 } work || dpi == 0)
                return;

            var pos = appWindow.Position;
            var size = appWindow.Size;
            var fit = WindowPlacement.Fit(pos.X, pos.Y, size.Width, size.Height,
                work.X, work.Y, work.Width, work.Height, dpi / 96d);
            window.MinimumWidth = fit.MinWidth;
            window.MinimumHeight = fit.MinHeight;
            if (appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored }
                && (pos.X != fit.X || pos.Y != fit.Y || size.Width != fit.Width || size.Height != fit.Height))
                appWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(fit.X, fit.Y, fit.Width, fit.Height));
        }
        catch (Exception ex) { SessionLog.Record(SessionEvent.UiCallbackFailed, ex, operation: UiOperation.WindowMessage); }
    }

    private void OnRequestedThemeChanged(object? sender, AppThemeChangedEventArgs e) =>
        _platformWindow?.DispatcherQueue.TryEnqueue(ApplyTitleBarTheme);

    private void ApplyTitleBarTheme()
    {
        if (_appWindow is null || !AppWindowTitleBar.IsCustomizationSupported())
            return;

        var background = AppPalette.Get("WorkspaceRail").ToWindowsColor();
        var foreground = AppPalette.Get("TextPrimary").ToWindowsColor();
        var titleBar = _appWindow.TitleBar;
        titleBar.ButtonBackgroundColor = titleBar.ButtonInactiveBackgroundColor = background;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonInactiveForegroundColor = AppPalette.Get("TextMuted").ToWindowsColor();
        titleBar.ButtonHoverBackgroundColor = AppPalette.Get("WorkspaceSelection").ToWindowsColor();
        titleBar.ButtonPressedBackgroundColor = AppPalette.Get("Outline").ToWindowsColor();
        titleBar.ButtonHoverForegroundColor = titleBar.ButtonPressedForegroundColor = foreground;
    }

    private async void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        // ClosingEventArgs is only valid during the synchronous callback. Keep
        // the window alive until the user chooses Exit and shutdown completes.
        args.Cancel = !_canCloseWindow;
        if (_isExiting) return;
        try
        {
            if (_platformWindow?.Content?.XamlRoot is not { } root || WindowsDialogs.IsOpen(root)) return;
            bool remembered = GetRememberCloseChoice();
            bool minimize;
            if (remembered) minimize = GetMinimizeToTray();
            else
            {
                var remember = new Microsoft.UI.Xaml.Controls.CheckBox
                {
                    Content = LocalizationManager.Text("window.remember_choice")
                };
                var panel = new StackPanel { Spacing = 10 };
                panel.Children.Add(new TextBlock
                {
                    Text = LocalizationManager.Text("window.close_prompt"),
                    TextWrapping = TextWrapping.Wrap
                });
                panel.Children.Add(remember);
                var dialog = new ContentDialog
                {
                    Title = LocalizationManager.Text("window.close_title"),
                    Content = panel,
                    PrimaryButtonText = LocalizationManager.Text("window.send_to_tray"),
                    SecondaryButtonText = LocalizationManager.Text("window.exit_app"),
                    CloseButtonText = LocalizationManager.Text("common.cancel"),
                    XamlRoot = root
                };
                var result = await WindowsDialogs.TryShowAsync(dialog, closing: true);
                if (_isExiting || sender.Id.Value != _appWindow?.Id.Value ||
                    result is not (ContentDialogResult.Primary or ContentDialogResult.Secondary)) return;
                minimize = result == ContentDialogResult.Primary;
                if (remember.IsChecked == true)
                {
                    // Never enable a stale exit preference if the first write fails.
                    SetMinimizeToTray(minimize);
                    SetRememberCloseChoice(true);
                }
            }

            if (minimize)
            {
                if (!remembered) ShowBackgroundNotification();
                sender.Hide();
                RaiseWindowVisibilityChanged();
            }
            else ExitApplication(SessionEvent.WindowExit);
        }
        catch (Exception ex)
        {
            SessionLog.Record(SessionEvent.CloseFailed, ex);
        }
    }

    private void PrepareForShutdown()
    {
        _isExiting = true;
        _isResizeMoveActive = false;

        if (_appWindow is not null)
        {
            try
            {
                _appWindow.Closing -= OnAppWindowClosing;
            }
            catch (Exception ex)
            {
                SessionLog.Record(SessionEvent.ShutdownFailed, ex);
            }
            _appWindow = null;
        }

        if (_subclassProc is not null && _windowHandle != IntPtr.Zero)
        {
            try
            {
                RemoveWindowSubclass(_windowHandle, _subclassProc, 1);
            }
            catch (Exception ex)
            {
                SessionLog.Record(SessionEvent.ShutdownFailed, ex);
            }
            _subclassProc = null;
            _windowHandle = IntPtr.Zero;
        }

        if (_trayIcon is not null)
        {
            try
            {
                _trayIcon.LeftClickCommand = null;
                _trayIcon.DoubleClickCommand = null;
                _trayMenu?.Detach();
                _trayIcon.Icon = null;
            }
            catch (Exception ex)
            {
                SessionLog.Record(SessionEvent.ShutdownFailed, ex);
            }
        }

        _platformWindow = null;
        _trayMenu = null;
        _trayIcon = null;
        _isTrayIconInitialized = false;
    }

    private void EnsureTrayIconInitialized()
    {
        if (_isExiting || _trayIcon is null)
            return;

        try
        {
            // The shell and app themes can differ, even when both follow Windows.
            var appearance = (DarkInk: UsesLightTaskbar(), Size: GetSystemMetrics(49)); // SM_CXSMICON
            if (_trayAppearance != appearance)
            {
                // Load the matching ICO frame directly. TaskbarIcon disposes the previous Icon on change.
                if (FindTrayAsset(appearance.DarkInk ? "weave-dark.ico" : "weave-light.ico") is { } path)
                    _trayIcon.Icon = new System.Drawing.Icon(path, appearance.Size, appearance.Size);
                else if ((FindTrayAsset("weave.scale-100.png") ?? FindTrayAsset("weave.png")) is { } fallback)
                    _trayIcon.IconSource = ImageSource.FromFile(fallback);
                _trayAppearance = appearance;
            }
            if (_isTrayIconInitialized) return;
            _trayIcon.ForceCreate(false);
            _isTrayIconInitialized = _trayIcon.IsCreated;

            if (!_isTrayIconInitialized)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (_isExiting || _trayIcon is null)
                        return;

                    _trayIcon.ForceCreate(false);
                    _isTrayIconInitialized = _trayIcon.IsCreated;
                });
            }
        }
        catch (Exception ex)
        {
            SessionLog.Record(SessionEvent.UiCallbackFailed, ex, operation: UiOperation.Tray);
        }
    }

    private static bool UsesLightTaskbar()
    {
        try
        {
            return Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme", 0) is 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private static string? FindTrayAsset(string fileName)
    {
        // The standalone EXE extracts the ICO alongside native runtime files.
        var nativeDirectories = (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var directory in nativeDirectories.Prepend(AppContext.BaseDirectory))
        {
            var iconPath = Path.Combine(directory, fileName);
            if (File.Exists(iconPath))
                return iconPath;
        }

        return null;
    }

    private void ShowBackgroundNotification()
    {
        if (_isExiting)
            return;

        try
        {
            _trayIcon?.ShowNotification(
                AppBrand.Name,
                LocalizationManager.Text("tray.background_notification"),
                NotificationIcon.Info,
                customIconHandle: null,
                largeIcon: false,
                respectQuietTime: true,
                realtime: false,
                sound: false,
                timeout: TimeSpan.FromSeconds(2));
        }
        catch
        {
        }
    }

    // UISettings.AnimationsEnabledChanged is unavailable before Windows 10 2004.
    internal static event EventHandler? ClientAnimationChanged;

    private void EnsureResizeSubclass()
    {
        if (_isExiting || _windowHandle == IntPtr.Zero || _subclassProc is not null)
            return;

        _subclassProc = WindowSubclassProc;
        SetWindowSubclass(_windowHandle, _subclassProc, 1, IntPtr.Zero);
    }

    private IntPtr WindowSubclassProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData)
    {
        // Never propagate a managed event-handler exception across the Win32 callback.
        try { HandleWindowMessage(hWnd, message, wParam); }
        catch (Exception ex) { SessionLog.Record(SessionEvent.UiCallbackFailed, ex, operation: UiOperation.WindowMessage); }
        return DefSubclassProc(hWnd, message, wParam, lParam);
    }

    private void HandleWindowMessage(IntPtr hWnd, uint message, IntPtr wParam)
    {
        switch (message)
        {
            case 0x001A when wParam == 0x1043: // WM_SETTINGCHANGE, SPI_SETCLIENTAREAANIMATION
                ClientAnimationChanged?.Invoke(this, EventArgs.Empty);
                break;
            case 0x001A when wParam == 0x002F: // SPI_SETWORKAREA
            case 0x007E: // WM_DISPLAYCHANGE
            case 0x02E0: // WM_DPICHANGED
                _platformWindow?.DispatcherQueue.TryEnqueue(FitWindowToDisplay);
                goto case 0x031A;
            case 0x001A when wParam == IntPtr.Zero: // WM_SETTINGCHANGE, including ImmersiveColorSet
            case 0x031A: // WM_THEMECHANGED
                _platformWindow?.DispatcherQueue.TryEnqueue(EnsureTrayIconInitialized);
                break;
            case 0x0016 when wParam != IntPtr.Zero: // WM_ENDSESSION, confirmed logoff or shutdown
                SessionLog.Record(SessionEvent.SystemSessionEnding);
                break;
            case WmEnterSizeMove:
                _isResizeMoveActive = true;
                break;

            case WmExitSizeMove:
                _isResizeMoveActive = false;
                if (!_isExiting) RaiseWindowResizeCompleted();
                break;

            case WmNcDestroy:
                if (_subclassProc is not null)
                {
                    RemoveWindowSubclass(hWnd, _subclassProc, 1);
                }
                _subclassProc = null;
                _windowHandle = IntPtr.Zero;
                _isResizeMoveActive = false;
                break;
        }
    }

    private const uint WmEnterSizeMove = 0x0231;
    private const uint WmExitSizeMove = 0x0232;
    private const uint WmNcDestroy = 0x0082;

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, uint uIdSubclass, IntPtr dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, uint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData);
#endif
}
