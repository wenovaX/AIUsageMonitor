using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.PlatformImplementations;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;

namespace AIUsageMonitor;

public partial class MainPage
{
    // The native project picker and API key dialog also need this XamlRoot.
    private Microsoft.UI.Xaml.Window? _platformWindow;

    private sealed class MainPagePlatform(MainPage page) : IMainPagePlatform
    {
        private WindowsTrayMenu? _trayMenu;
        private UIElement? _inputRoot;
        private readonly KeyEventHandler _workspaceKeyDown = page.OnWorkspacePreviewKeyDown;

        public void PrepareLayout()
        {
            page.Content = null;
            page.Content = new WorkspaceScaleLayout(page.WorkspaceRoot);
        }

        public void ObserveLoad()
        {
            page.Loaded += OnPageLoaded;
#if DOCUMENTATION_PREVIEW
            if (DocumentationPreview.Enabled && Environment.GetCommandLineArgs().Contains("--capture"))
                page.Loaded += page.CaptureDocumentationAsync;
#endif
        }

        public void ConnectWindow(bool interactive)
        {
            if (interactive)
            {
                if (_trayMenu is null)
                {
                    _trayMenu = new WindowsTrayMenu(page.PopulateTrayMenu);
                    page.WorkspaceRoot.Children.Insert(0, _trayMenu.Icon);
                }
                page._platformManager.Current.ConfigureTrayIcon(_trayMenu, page.ShowAppCommand,
                    page.ExitAppCommand, page.DoubleClickTrayIconCommand);
            }

            // The documentation build still uses keyboard and pointer shortcuts.
            AttachWindowInputHandlers();
        }

        public void SetWindowHidden(bool hidden)
        {
            if (!hidden) AttachWindowInputHandlers();
            if (page._tabContentCache.GetValueOrDefault("Workspace") is WorkspaceHomeView home)
                home.SetWindowHidden(hidden);
        }

        public void SetOffline(WorkspaceHomeView? workspace, bool offline)
        {
            SessionLog.Record(offline ? SessionEvent.NetworkOffline : SessionEvent.NetworkRestored);
            workspace?.SetOffline(offline);
        }

        public void AfterShutdown()
        {
            page.Loaded -= OnPageLoaded;
            DetachWindowInput();
        }

        private void OnPageLoaded(object? sender, EventArgs e) => AttachWindowInputHandlers();

        private void AttachWindowInputHandlers()
        {
            // HandlerChanged can precede Window.Content. Retry on Loaded and track
            // the actual subscribed root so replacing it won't leave a stale handler.
            if (page._refresh.Stopping ||
                page.Window?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window window ||
                window.Content is not UIElement root ||
                (ReferenceEquals(page._platformWindow, window) && ReferenceEquals(_inputRoot, root)))
                return;

            DetachWindowInput();
            page._platformWindow = window;
            _inputRoot = root;
            // Observe handled F5 on one route only, before text controls consume it.
            root.AddHandler(UIElement.PreviewKeyDownEvent, _workspaceKeyDown, true);
            root.KeyDown += OnWindowKeyDown;
            root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnWindowPointerPressed), true);
            window.Activated += OnWindowActivationChanged;
        }

        private void DetachWindowInput()
        {
            if (_inputRoot is not { } root || page._platformWindow is not { } window) return;
            root.RemoveHandler(UIElement.PreviewKeyDownEvent, _workspaceKeyDown);
            root.KeyDown -= OnWindowKeyDown;
            root.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnWindowPointerPressed));
            window.Activated -= OnWindowActivationChanged;
            _inputRoot = null;
            page._platformWindow = null;
        }

        private void OnWindowPointerPressed(object sender, PointerRoutedEventArgs e)
        {
            var source = e.OriginalSource as UIElement;
            if (page.AccountMenuOverlay.IsVisible && !IsNativeDescendant(source, page.AccountMenuPopup) &&
                !IsNativeDescendant(source, page._accountMenuButton))
                page.DismissAccountMenu(restoreFocus: false);

            if (page.TabContentHost.Content is WorkspaceHomeView workspace)
            {
                // Timestamp is in microseconds. The first menu layout can stall the UI
                // thread, so measure the physical clicks instead of callback arrival.
                var point = e.GetCurrentPoint(null);
                workspace.DismissPopupsOutside(source,
                    point.Properties.IsRightButtonPressed ? (long)(point.Timestamp / 1000) : null);
            }
        }

        private void OnWindowActivationChanged(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState != Microsoft.UI.Xaml.WindowActivationState.Deactivated)
            {
                AttachWindowInputHandlers();
                return;
            }

            page.DismissAccountMenu(restoreFocus: false);
            if (page.TabContentHost.Content is WorkspaceHomeView workspace)
            {
                workspace.DismissCardMenu(restoreFocus: false);
                workspace.DismissViewOptions(restoreFocus: false);
            }
        }

        private void OnWindowKeyDown(object sender, KeyRoutedEventArgs e)
        {
#if DOCUMENTATION_PREVIEW
            if (e.Key == VirtualKey.F8 && page.Handler?.PlatformView is FrameworkElement previewRoot)
            {
                e.Handled = true;
                var name = page.CurrentTab switch
                {
                    "Settings" => "Guide-Settings",
                    "About" => "Guide-About",
                    _ when page.AccountMenuOverlay.IsVisible => "Guide-Accounts",
                    _ when page.TabContentHost.Content is WorkspaceHomeView { IsPreviewDetailOpen: true } => "Account-Details",
                    _ => "Workspace"
                };
                _ = DocumentationPreview.CaptureAsync(previewRoot, name);
                return;
            }
#endif
            if (e.Key == VirtualKey.Escape && (page.DismissAccountMenu() ||
                page.TabContentHost.Content is WorkspaceHomeView workspace &&
                (workspace.DismissCardMenu() || workspace.DismissViewOptions() || workspace.DismissSearch() || workspace.DismissDetails())))
            {
                e.Handled = true;
                return;
            }
        }
    }

    internal static bool IsNativeDescendant(UIElement? source, VisualElement? view)
    {
        if (view?.Handler?.PlatformView is not UIElement target)
            return false;

        for (DependencyObject? current = source; current is not null;
             current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, target))
                return true;
        }
        return false;
    }

#if DOCUMENTATION_PREVIEW
    private async void CaptureDocumentationAsync(object? sender, EventArgs e)
    {
        Loaded -= CaptureDocumentationAsync;
        var options = Environment.GetCommandLineArgs();
        if (options.Contains("--reference") && !options.Contains("--minimum"))
        {
            Window!.Width = 1280;
            Window.Height = 1055;
            IsAnonymousMode = true;
        }
        else if (options.Contains("--minimum") || options.Contains("--default"))
        {
            bool minimum = options.Contains("--minimum");
            Window!.Width = minimum ? Window.MinimumWidth : 1130;
            Window.Height = minimum ? Window.MinimumHeight : 900;
        }
        await Task.Delay(1500);
        if (Handler?.PlatformView is not FrameworkElement root || TabContentHost.Content is not WorkspaceHomeView workspace)
            return;
        if (options.Contains("--perf"))
        {
            await workspace.MeasurePreviewAsync(this);
            Microsoft.Maui.Controls.Application.Current?.Quit();
            return;
        }
        if (options.Contains("--check-tray"))
            await CheckWindowsTrayAndShortcutsAsync();
        if (options.Contains("--check-activation"))
            await SingleInstance.CheckActivationAsync((Microsoft.UI.Xaml.Window)Window!.Handler!.PlatformView!, workspace.CheckPreviewVisibility);
        if (options.Contains("--guide") && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root.XamlRoot) is UIElement focus)
        {
            focus.UseSystemFocusVisuals = false;
            await Task.Delay(100);
        }
        await DocumentationPreview.CaptureAsync(root, "Workspace");
        if (options.Contains("--check-login"))
        {
            await workspace.CheckCodexMenuAsync(root);
            var original = IsAnonymousMode;
            IsAnonymousMode = false;
            BeginLoginWait(new Models.CloudAccount { id = "atlas" });
            await Task.Delay(350);
            if (!LoginTarget.IsVisible || LoginTargetEmail.Text != "atlas@example.com")
                throw new InvalidOperationException("Selected account missing from login.");
            await DocumentationPreview.CaptureAsync(root, "LoginTarget");
            IsAnonymousMode = true;
            await Task.Delay(250);
            if (LoginTargetEmail.IsVisible || !string.IsNullOrEmpty(LoginTargetEmail.Text) ||
                LoginTargetName.Text.Contains("Atlas", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Private login hint visible.");
            await DocumentationPreview.CaptureAsync(root, "LoginAnonymous");
            IsLoginWaiting = false;
            IsAnonymousMode = original;
            BeginLoginWait(null);
            if (LoginTarget.IsVisible) throw new InvalidOperationException("New login retained a previous account.");
            await Task.Delay(500);
            await DocumentationPreview.CaptureAsync(root, "LoginWaiting");
            IsLoginWaiting = false;
            foreach (var provider in new[] { AiProvider.Antigravity, AiProvider.Codex })
            {
                ShowLoginNotice(provider);
                await Task.Delay(500);
                await DocumentationPreview.CaptureAsync(root, $"Connected-{provider}");
            }
            ClearLoginNotice();
        }
#if WINDOWS_PROJECTS
        if (options.Contains("--check-launch"))
            await CheckLaunchSheetAsync(root.XamlRoot);
#endif
        if (options.Contains("--reference"))
            await workspace.CaptureRefreshPreviewAsync(root);
        if (options.Contains("--check-cards"))
            await workspace.CheckPreviewCardsAsync(root);
        await workspace.OpenPreviewDetailAsync();
        await Task.Delay(650);
        await DocumentationPreview.CaptureAsync(root, "Account-Details");
        if (options.Contains("--check-cards")) await workspace.CheckTabReturnAsync(this);
#if WINDOWS_PROJECTS
        if (options.Contains("--check-projects"))
        {
            CurrentTab = "Projects";
            await Task.Delay(450);
            var projectTab = (ProjectsTabView)TabContentHost.Content!;
            int visit = ProjectVisit;
            await projectTab.CheckLayoutAsync(root);
            CurrentTab = "About";
            if (IsProjectVisit(projectTab, visit)) throw new InvalidOperationException("Expired project visit accepted.");
            await Task.Delay(400);
            await DocumentationPreview.CaptureAsync(root, "About");
        }
        else if (options.Contains("--guide"))
        {
            CurrentTab = "Projects";
            await Task.Delay(450);
            ((ProjectsTabView)TabContentHost.Content!).ShowGuideProjects();
            await Task.Delay(450);
            await DocumentationPreview.CaptureAsync(root, "Projects");
        }
#endif
        CurrentTab = "Settings";
        await Task.Delay(750);
        if (options.Contains("--check-cards"))
            await ((SettingsTabView)TabContentHost.Content!).CheckCliViewAsync();
        await DocumentationPreview.CaptureAsync(root, "Guide-Settings");
        Microsoft.Maui.Controls.Application.Current?.Quit();
    }
#endif
}
