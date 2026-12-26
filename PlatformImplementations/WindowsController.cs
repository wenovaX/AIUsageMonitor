using System.Diagnostics;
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
    private Microsoft.Maui.Controls.MenuFlyoutItem? _showAppMenuItem;
    private Microsoft.UI.Xaml.Window? _platformWindow;
    private AppWindow? _appWindow;
    private IntPtr _windowHandle;
    private SubclassProc? _subclassProc;
    private bool _isCloseDialogOpen;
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
        window.Title = "AIUsageMonitor";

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
                Debug.WriteLine($"Window destroy cleanup failed: {ex.Message}");
            }
        };

        window.HandlerChanged += OnWindowHandlerChanged;
#endif
    }

    public override void ConfigureTrayIcon(object trayIcon, ICommand showCommand, ICommand exitCommand, ICommand activateCommand)
    {
#if WINDOWS
        if (trayIcon is not TaskbarIcon taskbarIcon)
            return;

        _trayIcon = taskbarIcon;
        _trayIcon.DoubleClickCommand = activateCommand;
        _trayIcon.LeftClickCommand = activateCommand;
        _trayIcon.IconSource ??= ResolveTrayIconSource();

        _showAppMenuItem = new Microsoft.Maui.Controls.MenuFlyoutItem
        {
            Text = LocalizationManager.Text("tray.show_app"),
            Command = showCommand,
            IsEnabled = false
        };

        var menuFlyout = new Microsoft.Maui.Controls.MenuFlyout();
        menuFlyout.Add(_showAppMenuItem);
        menuFlyout.Add(new Microsoft.Maui.Controls.MenuFlyoutSeparator());
        menuFlyout.Add(new Microsoft.Maui.Controls.MenuFlyoutItem
        {
            Text = LocalizationManager.Text("tray.exit_app"),
            Command = exitCommand
        });
        FlyoutBase.SetContextFlyout(_trayIcon, menuFlyout);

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

            if (_appWindow?.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
                presenter.Restore(true);
            _appWindow?.Show(true);
            _appWindow?.MoveInZOrderAtTop();
            _platformWindow?.Activate();
            if (_windowHandle != IntPtr.Zero) SetForegroundWindow(_windowHandle);
            UpdateTrayMenuState(false);
            RaiseWindowVisibilityChanged();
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
                Debug.WriteLine($"Application quit failed: {ex.Message}");
            }
            finally
            {
                _canCloseWindow = true;
                Microsoft.Maui.Controls.Application.Current?.Quit();
            }
        });
    }

    public override bool GetMinimizeToTray() => Preferences.Default.Get("MinimizeToTray", true);

    public override void SetMinimizeToTray(bool value) => Preferences.Default.Set("MinimizeToTray", value);

    public override bool GetRememberCloseChoice() => Preferences.Default.Get("RememberCloseChoice", false);

    public override void SetRememberCloseChoice(bool value) => Preferences.Default.Set("RememberCloseChoice", value);

#if WINDOWS
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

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
        ApplyTitleBarTheme();

        appWindow.Closing -= OnAppWindowClosing;
        appWindow.Closing += OnAppWindowClosing;
        SingleInstance.Listen(ShowMainWindow);
        SessionLog.Record(SessionEvent.WindowReady);

        EnsureTrayIconInitialized();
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
        try
        {
            var rememberChoice = GetRememberCloseChoice();
            var minimizeToTray = GetMinimizeToTray();

            if (_isExiting)
            {
                args.Cancel = !_canCloseWindow;
                return;
            }

            if (rememberChoice)
            {
                if (minimizeToTray)
                {
                    args.Cancel = true;
                    sender.Hide();
                    UpdateTrayMenuState(true);
                    RaiseWindowVisibilityChanged();
                }
                else
                {
                    args.Cancel = true;
                    ExitApplication(SessionEvent.WindowExit);
                }

                return;
            }

            args.Cancel = true;

            if (_isCloseDialogOpen || _platformWindow?.Content?.XamlRoot is null)
                return;

            _isCloseDialogOpen = true;
            try
            {
                var rememberChoiceCheckBox = new Microsoft.UI.Xaml.Controls.CheckBox
                {
                    Content = LocalizationManager.Text("window.remember_choice")
                };

                var panel = new StackPanel { Spacing = 10 };
                panel.Children.Add(new TextBlock
                {
                    Text = LocalizationManager.Text("window.close_prompt"),
                    TextWrapping = TextWrapping.Wrap
                });
                panel.Children.Add(rememberChoiceCheckBox);

                var dialog = new ContentDialog
                {
                    Title = LocalizationManager.Text("window.close_title"),
                    Content = panel,
                    PrimaryButtonText = LocalizationManager.Text("window.send_to_tray"),
                    SecondaryButtonText = LocalizationManager.Text("window.exit_app"),
                    CloseButtonText = LocalizationManager.Text("common.cancel"),
                    XamlRoot = _platformWindow.Content.XamlRoot
                };

                var result = await dialog.ShowAsync();
                bool saveChoice = rememberChoiceCheckBox.IsChecked == true;

                if (result == ContentDialogResult.Primary)
                {
                    if (saveChoice)
                    {
                        SetRememberCloseChoice(true);
                        SetMinimizeToTray(true);
                    }

                    ShowBackgroundNotification();
                    sender.Hide();
                    UpdateTrayMenuState(true);
                    RaiseWindowVisibilityChanged();
                }
                else if (result == ContentDialogResult.Secondary)
                {
                    if (saveChoice)
                    {
                        SetRememberCloseChoice(true);
                        SetMinimizeToTray(false);
                    }

                    ExitApplication(SessionEvent.WindowExit);
                }
            }
            finally
            {
                _isCloseDialogOpen = false;
            }
        }
        catch (Exception ex)
        {
            SessionLog.Record(SessionEvent.CloseFailed, ex);
            Debug.WriteLine($"Window closing failed: {ex.Message}");
            if (!_isExiting)
            {
                args.Cancel = false;
            }
        }
    }

    private void PrepareForShutdown()
    {
        _isExiting = true;
        _isResizeMoveActive = false;
        _isCloseDialogOpen = false;

        if (_appWindow is not null)
        {
            try
            {
                _appWindow.Closing -= OnAppWindowClosing;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AppWindow closing cleanup failed: {ex.Message}");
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
                Debug.WriteLine($"Window subclass cleanup failed: {ex.Message}");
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
                FlyoutBase.SetContextFlyout(_trayIcon, null);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Tray cleanup failed: {ex.Message}");
            }
        }

        _platformWindow = null;
        _showAppMenuItem = null;
        _isTrayIconInitialized = false;
    }

    private void EnsureTrayIconInitialized()
    {
        if (_isExiting || _trayIcon is null || _isTrayIconInitialized)
            return;

        try
        {
            _trayIcon.IconSource ??= ResolveTrayIconSource();
            _trayIcon.ForceCreate(false);
            _isTrayIconInitialized = _trayIcon.IsCreated;

            if (!_isTrayIconInitialized)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (_isExiting || _trayIcon is null)
                        return;

                    _trayIcon.IconSource ??= ResolveTrayIconSource();
                    _trayIcon.ForceCreate(false);
                    _isTrayIconInitialized = _trayIcon.IsCreated;
                });
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Tray icon initialization failed: {ex.Message}");
        }
    }

    private ImageSource ResolveTrayIconSource()
    {
        const string trayIconFileName = "trayicon.ico";
        // The standalone EXE extracts the ICO alongside native runtime files.
        var nativeDirectories = (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var directory in nativeDirectories.Prepend(AppContext.BaseDirectory))
        {
            var iconPath = Path.Combine(directory, trayIconFileName);
            if (File.Exists(iconPath))
                return ImageSource.FromFile(iconPath);
        }

        return new GeneratedIconSource
        {
            Text = "A",
            Background = new SolidColorBrush(Color.FromArgb("#10b981")),
            Foreground = new SolidColorBrush(Colors.White),
            FontSize = 72
        };
    }

    private void UpdateTrayMenuState(bool isMinimizedToTray)
    {
        if (_isExiting)
            return;

        if (_showAppMenuItem is not null)
        {
            _showAppMenuItem.IsEnabled = isMinimizedToTray;
        }
    }

    private void ShowBackgroundNotification()
    {
        if (_isExiting)
            return;

        try
        {
            _trayIcon?.ShowNotification(
                "AIUsageMonitor",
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
        switch (message)
        {
            case 0x001A when wParam == 0x1043: // WM_SETTINGCHANGE, SPI_SETCLIENTAREAANIMATION
                ClientAnimationChanged?.Invoke(this, EventArgs.Empty);
                break;
            case 0x0016 when wParam != IntPtr.Zero: // WM_ENDSESSION, confirmed logoff or shutdown
                SessionLog.Record(SessionEvent.SystemSessionEnding);
                break;
            case WmEnterSizeMove:
                _isResizeMoveActive = true;
                break;

            case WmExitSizeMove:
                _isResizeMoveActive = false;
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (!_isExiting)
                    {
                        RaiseWindowResizeCompleted();
                    }
                });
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

        return DefSubclassProc(hWnd, message, wParam, lParam);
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
