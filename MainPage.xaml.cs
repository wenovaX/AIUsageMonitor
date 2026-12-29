using AIUsageMonitor.Models;
using AIUsageMonitor.Localization;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
#if WINDOWS
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;
#endif
namespace AIUsageMonitor;

public partial class MainPage : ContentPage
{
    private readonly AccountManagerService _accountManager;
    private readonly CodexAccountManagerService _codexAccountManager;
    private readonly CodexCliService _codexCli;
    private readonly PlatformManager _platformManager;
    private readonly NotificationService _notificationService;
    private readonly AccountDigestCoordinator _accountDigestCoordinator;
    private readonly AccountActions _actions;
    private readonly WorkspaceHomeViewModel _workspaceHomeViewModel;
    private readonly Dictionary<string, MainPageTabView> _tabContentCache = new(StringComparer.Ordinal);


    // Tab Navigation Logic
    private string _currentTab = "Workspace";
    public string CurrentTab
    {
        get => _currentTab;
        set 
        { 
            if (_currentTab == value)
                return;

            DismissAccountMenu(restoreFocus: false);
            if (TabContentHost.Content is WorkspaceHomeView workspace)
            {
                workspace.DismissCardMenu(restoreFocus: false);
                workspace.DismissViewOptions(restoreFocus: false);
            }

            _currentTab = value;

            OnPropertyChanged(); 
            ShowTabContent(value);
#if !MACCATALYST
            NotifyStatsChanged();
#endif
        }
    }

    private bool _isAnonymousMode;
    public bool IsAnonymousMode
    {
        get => _isAnonymousMode;
        set 
        { 
            _isAnonymousMode = value; 
            OnPropertyChanged(); 
            
            // Sync with all accounts
            foreach (var acc in Accounts) acc.IsAnonymous = _isAnonymousMode;
            foreach (var acc in CodexAccounts) acc.IsAnonymous = _isAnonymousMode;
            RenderWorkspaceOverview();
        }
    }


    private bool _isBusy;
    public new bool IsBusy
    {
        get => _isBusy;
        set { _isBusy = value; OnPropertyChanged(); }
    }


    public bool SupportsTray => _platformManager.Current.SupportsTray;

    public bool MinimizeToTray
    {
        get => _platformManager.Current.GetMinimizeToTray();
        set { _platformManager.Current.SetMinimizeToTray(value); OnPropertyChanged(); }
    }

    public bool RememberCloseChoice
    {
        get => _platformManager.Current.GetRememberCloseChoice();
        set { _platformManager.Current.SetRememberCloseChoice(value); OnPropertyChanged(); }
    }

    private readonly RefreshSession _refresh;
#if WINDOWS
    private Microsoft.UI.Xaml.Window? _platformWindow;
#endif

    private bool _isLoginWaiting;
    public bool IsLoginWaiting
    {
        get => _isLoginWaiting;
        set
        {
            if (value) ClearLoginNotice();
            _isLoginWaiting = value;
            OnPropertyChanged();
        }
    }

    private Microsoft.Maui.Controls.Window? _loginNoticeWindow;
    private int _loginNoticeVersion;

    private void ClearLoginNotice()
    {
        if (_loginNoticeWindow != null) _loginNoticeWindow.Activated -= RevealLoginNotice;
        _loginNoticeWindow = null;
        _loginNoticeVersion++;
        LoginNotice.IsVisible = false;
    }

    private void ShowLoginNotice(AiProvider provider, string messageKey = "login.connected")
    {
        if (_refresh.Stopping) return;
        ClearLoginNotice();
        LoginNoticeText.Text = LocalizationManager.Format(messageKey, provider.Label());
        LoginNoticeHint.IsVisible = messageKey == "login.agy_verified";
        // The browser usually still has focus when the CLI finishes signing in.
        if (Window is { IsActivated: false } window && !DocumentationPreview.Enabled)
        {
            _loginNoticeWindow = window;
            window.Activated += RevealLoginNotice;
        }
        else RevealLoginNotice(null, EventArgs.Empty);
    }

    private void RevealLoginNotice(object? sender, EventArgs args)
    {
        ClearLoginNotice();
        if (_refresh.Stopping || IsLoginWaiting) return;
        LoginNotice.IsVisible = true;
        LoginNotice.Reveal();
        int version = _loginNoticeVersion;
        Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(4), () =>
        {
            if (version == _loginNoticeVersion) ClearLoginNotice();
        });
    }

    public string AboutVersionLabel => LocalizationManager.Format("about.version", $"v{AppRelease.Version}");
    public IReadOnlyList<string> LanguageOptions { get; } =
    [
        LocalizationManager.Text("settings.language_system"),
        "English",
        "한국어"
    ];
    public int LanguageSelectionIndex => LocalizationManager.NormalizePreference(NotificationSettings.LanguageCode) switch
    {
        "en" => 1,
        "ko" => 2,
        _ => 0
    };

    internal void OnThemeSelected(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string theme } ||
            Microsoft.Maui.Controls.Application.Current is not { } app)
            return;

        NotificationSettings.ThemeCode = theme;
        AppPalette.Apply(app, NotificationSettings.ThemeCode);
        NotificationSettings.RefreshStatusColors();
        UpdateWorkspaceNavigation();
        if (_tabContentCache.TryGetValue("Workspace", out var view) && view is WorkspaceHomeView home)
            home.ApplyTheme();
    }

    public NotificationSettings NotificationSettings => _notificationService.Settings;

    public ObservableCollection<CloudAccount> Accounts => _accountManager.Accounts;
    public ObservableCollection<CodexAccount> CodexAccounts => _codexAccountManager.Accounts;

    internal MainPage(
        PlatformManager platformManager,
        NotificationService notificationService,
        AccountDigestCoordinator accountDigestCoordinator,
        AccountActions actions,
        AccountDirectory directory,
        WorkspaceHomeViewModel workspaceHomeViewModel,
        AccountManagerService accountManager,
        CodexAccountManagerService codexAccountManager,
        IRefreshProviders refreshProviders,
        CodexCliService codexCli)
    {
        _platformManager = platformManager;
        _notificationService = notificationService;
        _accountDigestCoordinator = accountDigestCoordinator;
        _actions = actions;
        _workspaceHomeViewModel = workspaceHomeViewModel;
        _accountManager = accountManager;
        _codexAccountManager = codexAccountManager;
        _codexCli = codexCli;
        _directory = directory;
        _refresh = new RefreshSession(_directory, _providerSnapshots, refreshProviders,
            NotificationSettings.MaxConcurrentRefreshes, menuBar: OperatingSystem.IsMacCatalyst(),
            resetAccounts: ReadProviderAccounts);
        _refresh.PhaseChanged += UpdateWorkspaceRefreshState;
        _refresh.Updated += NotifyStatsChanged;
        _refresh.Invalidated += UpdateWorkspaceOverview;
        _refresh.SaveFailed += OnRefreshSaveFailed;
        _refresh.OfflineChanged += OnOfflineChanged;
        _platformManager.Current.Exiting += StopRefreshAsync;
        _notificationService.SaveFailed += OnSettingsSaveFailed;
        NotificationSettings.PropertyChanged += OnNotificationSettingsPropertyChanged;
        Debug.WriteLine($"Refresh concurrency initialized. Max={NotificationSettings.MaxConcurrentRefreshes}");

        InitializeComponent();
#if WINDOWS
        Content = null;
        Content = new WorkspaceScaleLayout(WorkspaceRoot);
#endif
        ShowAppCommand = new Command(() => OnShowAppFromTray(null, EventArgs.Empty));
        ExitAppCommand = new Command(() => OnExitAppFromTray(null, EventArgs.Empty));
        DoubleClickTrayIconCommand = new Command(() => OnShowAppFromTray(null, EventArgs.Empty));
        BindingContext = this;
        ShowTabContent(CurrentTab);
        HandlerChanged += OnHandlerChanged;
        Unloaded += OnUnloaded;
#if MACCATALYST
        Loaded += AttachMacPopupInput;
#endif
        
        Accounts.CollectionChanged += OnAccountsCollectionChanged;
        CodexAccounts.CollectionChanged += OnCodexAccountsCollectionChanged;
        UpdateDisplayIndices();
        if (!DocumentationPreview.Enabled)
            Loaded += OnInitialLoad;
#if DOCUMENTATION_PREVIEW && WINDOWS
        else if (Environment.GetCommandLineArgs().Contains("--capture"))
            Loaded += CaptureDocumentationAsync;
#endif
    }

#if DOCUMENTATION_PREVIEW && WINDOWS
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
        if (options.Contains("--check-activation"))
            await SingleInstance.CheckActivationAsync((Microsoft.UI.Xaml.Window)Window!.Handler!.PlatformView!);
        if (options.Contains("--guide") && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root.XamlRoot) is UIElement focus)
        {
            focus.UseSystemFocusVisuals = false;
            await Task.Delay(100);
        }
        await DocumentationPreview.CaptureAsync(root, "Workspace");
        if (options.Contains("--check-login"))
        {
            IsLoginWaiting = true;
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
        if (options.Contains("--reference"))
            await workspace.CaptureRefreshPreviewAsync(root);
        if (options.Contains("--check-cards"))
            await workspace.CheckPreviewCardsAsync(root);
        await workspace.OpenPreviewDetailAsync();
        await Task.Delay(650);
        await DocumentationPreview.CaptureAsync(root, "Account-Details");
        CurrentTab = "Settings";
        await Task.Delay(750);
        await DocumentationPreview.CaptureAsync(root, "Guide-Settings");
        Microsoft.Maui.Controls.Application.Current?.Quit();
    }
#endif

    private MainPageTabView GetTabContent(string tab)
    {
        if (!_tabContentCache.TryGetValue(tab, out var content))
        {
            content = tab switch
            {
                "Workspace" => new WorkspaceHomeView(_workspaceHomeViewModel),
                "Settings" => new SettingsTabView(),
                "About" => new AboutTabView(),
                _ => new WorkspaceHomeView(_workspaceHomeViewModel)
            };
            content.BindingContext = this;
            _tabContentCache[tab] = content;
        }

        return content;
    }

    private void ShowTabContent(string tab)
    {
        if (TabContentHost is null) return;
        TabContentHost.Show(GetTabContent(tab));
        UpdateWorkspaceNavigation();
        RenderWorkspaceOverview();
    }

    public ICommand ShowAppCommand { get; }
    public ICommand ExitAppCommand { get; }
    public ICommand DoubleClickTrayIconCommand { get; }

    private void OnHandlerChanged(object? sender, EventArgs e)
    {
        ConfigurePlatformUi();
#if WINDOWS
        AttachWindowInputHandlers();
#endif
    }

    private void OnSettingsSaveFailed() => MainThread.BeginInvokeOnMainThread(async () =>
    {
        if (_refresh.Stopping || Window == null) return;
        try
        {
            await DisplayAlertAsync(LocalizationManager.Text("settings.title"),
                LocalizationManager.Text("settings.save_failed"), LocalizationManager.Text("common.ok"));
        }
        catch (Exception ex) { Log.Error("Settings warning unavailable", ex); }
    });

    private void OnNotificationSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NotificationSettings.MaxConcurrentRefreshes))
            _refresh.SetMaxConcurrency(NotificationSettings.MaxConcurrentRefreshes);
#if MACCATALYST
        if (e.PropertyName == nameof(NotificationSettings.HideDockOnClose))
            ApplyDockPreference();
#endif
        if (e.PropertyName is nameof(NotificationSettings.RefreshIntervalMinutes) or nameof(NotificationSettings.EnableBackgroundRefresh))
            _refresh.Configure(NotificationSettings.EnableBackgroundRefresh, NotificationSettings.RefreshIntervalMinutes);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ConfigurePlatformUi();
#if WINDOWS
        AttachWindowInputHandlers();
#endif
    }

    private async void OnUnloaded(object? sender, EventArgs e)
    {
        ClearLoginNotice();
#if MACCATALYST
        DetachMacPopupInput();
        RemoveMenuObservers();
#endif
        try { await StopRefreshAsync(); }
        catch (Exception ex) { Log.Error("Unable to finish refresh shutdown", ex); }
        _platformManager.Current.Exiting -= StopRefreshAsync;
        _notificationService.SaveFailed -= OnSettingsSaveFailed;
        NotificationSettings.PropertyChanged -= OnNotificationSettingsPropertyChanged;
        Accounts.CollectionChanged -= OnAccountsCollectionChanged;
        CodexAccounts.CollectionChanged -= OnCodexAccountsCollectionChanged;
        _platformManager.Current.WindowVisibilityChanged -= OnPlatformWindowVisibilityChanged;
#if WINDOWS
        if (_platformWindow?.Content is UIElement rootElement)
        {
            DetachWindowInput(_platformWindow, rootElement);
        }
        _platformWindow = null;
#endif
    }

#if WINDOWS
    private H.NotifyIcon.TaskbarIcon? _trayIcon;
#endif

    private void ConfigurePlatformUi()
    {
        if (_refresh.Stopping || DocumentationPreview.Enabled)
            return;

        _platformManager.Current.WindowVisibilityChanged -= OnPlatformWindowVisibilityChanged;
        _platformManager.Current.WindowVisibilityChanged += OnPlatformWindowVisibilityChanged;
#if WINDOWS
        if (_trayIcon is null)
        {
            _trayIcon = new H.NotifyIcon.TaskbarIcon
            {
                ToolTipText = "AIUsageMonitor",
                NoLeftClickDelay = true
            };
            WorkspaceRoot.Children.Insert(0, _trayIcon);
        }
        _platformManager.Current.ConfigureTrayIcon(_trayIcon, ShowAppCommand, ExitAppCommand, DoubleClickTrayIconCommand);
#endif
    }

    private void OnAccountsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _providerSnapshots.Clear();
        if (_refresh.Stopping || e.Action == NotifyCollectionChangedAction.Move)
            return;

        UpdateWorkspaceOverview();
    }

    private void OnCodexAccountsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _providerSnapshots.Clear();
        if (_refresh.Stopping || e.Action == NotifyCollectionChangedAction.Move)
            return;

        UpdateWorkspaceOverview();
    }

    internal void OnDecreaseRefreshConcurrencyClicked(object? sender, EventArgs e) =>
        NotificationSettings.MaxConcurrentRefreshes--;

    internal void OnIncreaseRefreshConcurrencyClicked(object? sender, EventArgs e) =>
        NotificationSettings.MaxConcurrentRefreshes++;

    // The digest enumerates this once on the UI thread.
    private IEnumerable<(int Index, int Model, ModelQuotaInfo Quota)> VisibleAntigravityQuotas()
    {
        int index = 0;
        foreach (var account in Accounts)
        {
            index++;
            int model = 0;
            var hidden = account.HiddenModels.Count == 0 ? null
                : account.HiddenModels.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var quota in account.quotas)
            {
                if (quota.Disabled || hidden?.Contains(quota.display_name) == true) continue;
#if MACCATALYST
                if (!AntigravityCliStatus.IsWindowQuota(quota)) continue;
#endif
                yield return (index, ++model, quota);
            }
        }
    }

    private void OnShowAppFromTray(object? sender, EventArgs e)
    {
        _platformManager.Current.ShowMainWindow();
    }

    private void OnExitAppFromTray(object? sender, EventArgs e)
    {
        _platformManager.Current.ExitApplication();
    }

    private Task<bool> ConfirmBrowserLoginAsync(string provider, string detailKey = "login.browser_confirm_detail") =>
        DisplayAlertAsync(LocalizationManager.Text("login.browser_confirm_title"),
            LocalizationManager.Format(detailKey, provider), LocalizationManager.Text("login.open_browser"),
            LocalizationManager.Text("common.cancel"));

    private Task ShowOperationErrorAsync(AccountResult result, string title) =>
        result.ErrorKey is string key && !_refresh.Stopping
            ? DisplayAlertAsync(title, LocalizationManager.Text(key), LocalizationManager.Text("common.ok"))
            : Task.CompletedTask;

#if !MACCATALYST
    private Task LoginWithGoogleAsync(CloudAccount? existing = null, bool browserConfirmed = false) =>
        LoginAsync(AiProvider.Antigravity, browserConfirmed, request =>
            _actions.ConnectGoogleAsync(request, existing, IsAnonymousMode));
#endif

    private Task LoginViaCodexCliAsync(CodexAccount? existing = null, bool browserConfirmed = false) =>
        LoginAsync(AiProvider.Codex, browserConfirmed, request =>
            _actions.ConnectCodexAsync(request, existing, IsAnonymousMode));

    private async Task LoginAsync(AiProvider provider, bool browserConfirmed,
        Func<AccountOperations.Request, Task<AccountResult?>> connect)
    {
        using var request = _refresh.Operations.TryBegin();
        if (request == null || (!browserConfirmed && !await ConfirmBrowserLoginAsync(provider.Label())) ||
            !request.Ready) return;

        IsLoginWaiting = true;
        var result = await connect(request);
        IsLoginWaiting = false;
        if (_refresh.Stopping || result == null) return;
        if (result.Account is { } account)
        {
            _providerSnapshots.Invalidate(account);
            if (provider == AiProvider.Codex) UpdateCodexDisplayIndices();
            else UpdateDisplayIndices();
            NotifyStatsChanged();
            ShowLoginNotice(provider);
            QueueInitialRefresh(provider, account);
        }
        await ShowOperationErrorAsync(result, provider == AiProvider.Codex
            ? LocalizationManager.Text("login.add_codex_title") : provider.Label());
    }

    internal async void OnLanguageSelectionChanged(object? sender, EventArgs e)
    {
        if (sender is not Picker picker || picker.SelectedIndex is < 0 or > 2)
            return;

        string languageCode = picker.SelectedIndex switch
        {
            1 => "en",
            2 => "ko",
            _ => "system"
        };

        if (LocalizationManager.NormalizePreference(NotificationSettings.LanguageCode) == languageCode)
            return;

        NotificationSettings.LanguageCode = languageCode;
        OnPropertyChanged(nameof(LanguageSelectionIndex));
        await DisplayAlertAsync(
            LocalizationManager.Text("settings.language_restart_title"),
            LocalizationManager.Text("settings.language_restart_detail"),
            LocalizationManager.Text("common.ok"));
    }

    private void OnCancelLoginClicked(object? sender, EventArgs e)
    {
        _refresh.Operations.Cancel();
        IsLoginWaiting = false;
    }

    internal Task RefreshWorkspaceAsync() => _refresh.RefreshAllAsync(RefreshPriority.Manual);

    private WorkspaceHomeView? RefreshShortcutTarget =>
        CurrentTab == "Workspace" && !IsLoginWaiting && _refresh.Loaded && !_refresh.Stopping
            ? TabContentHost.Content as WorkspaceHomeView : null;

#if WINDOWS
    private void AttachWindowInputHandlers()
    {
        var platformWindow = Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;
        if (platformWindow is null || ReferenceEquals(_platformWindow, platformWindow))
            return;

        if (_platformWindow?.Content is UIElement previousRoot)
        {
            DetachWindowInput(_platformWindow, previousRoot);
        }

        _platformWindow = platformWindow;

        if (_platformWindow.Content is UIElement rootElement)
        {
            rootElement.KeyDown += OnWindowKeyDown;
            rootElement.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnWindowPointerPressed), true);
            _platformWindow.Activated += OnWindowActivationChanged;
        }
    }

    private void DetachWindowInput(Microsoft.UI.Xaml.Window window, UIElement root)
    {
        root.KeyDown -= OnWindowKeyDown;
        root.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnWindowPointerPressed));
        window.Activated -= OnWindowActivationChanged;
    }

    private void OnWindowPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var source = e.OriginalSource as UIElement;
        if (AccountMenuOverlay.IsVisible && !IsNativeDescendant(source, AccountMenuPopup) &&
            !IsNativeDescendant(source, _accountMenuButton))
            DismissAccountMenu(restoreFocus: false);

        if (TabContentHost.Content is WorkspaceHomeView workspace)
            workspace.DismissPopupsOutside(source);
    }

    private void OnWindowActivationChanged(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState != Microsoft.UI.Xaml.WindowActivationState.Deactivated)
            return;

        DismissAccountMenu(restoreFocus: false);
        if (TabContentHost.Content is WorkspaceHomeView workspace)
        {
            workspace.DismissCardMenu(restoreFocus: false);
            workspace.DismissViewOptions(restoreFocus: false);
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

    private static bool IsModifierDown(VirtualKey key) =>
        (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key) &
            Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

    private async void OnWindowKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.F5 && RefreshShortcutTarget is { } target &&
            !IsModifierDown(VirtualKey.Control) && !IsModifierDown(VirtualKey.Shift) &&
            !IsModifierDown(VirtualKey.Menu) && !IsModifierDown(VirtualKey.LeftWindows) &&
            !IsModifierDown(VirtualKey.RightWindows))
        {
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) await target.RefreshAllAsync();
            return;
        }

#if DOCUMENTATION_PREVIEW
        if (e.Key == VirtualKey.F8 && Handler?.PlatformView is FrameworkElement previewRoot)
        {
            e.Handled = true;
            var name = CurrentTab switch
            {
                "Settings" => "Guide-Settings",
                "About" => "Guide-About",
                _ when AccountMenuOverlay.IsVisible => "Guide-Accounts",
                _ when TabContentHost.Content is WorkspaceHomeView { IsPreviewDetailOpen: true } => "Account-Details",
                _ => "Workspace"
            };
            _ = DocumentationPreview.CaptureAsync(previewRoot, name);
            return;
        }
#endif
        if (e.Key == VirtualKey.Escape && (DismissAccountMenu() ||
            TabContentHost.Content is WorkspaceHomeView workspace &&
            (workspace.DismissCardMenu() || workspace.DismissViewOptions() || workspace.DismissSearch() || workspace.DismissDetails())))
        {
            e.Handled = true;
            return;
        }

    }
#endif

    private async Task ShowAccountErrorAsync(object? account)
    {
        var provider = account switch
        {
            CloudAccount => "Antigravity",
            CodexAccount => "Codex",
            _ => string.Empty
        };
        var msg = account switch
        {
            CloudAccount cloud => cloud.LastErrorMessage,
            CodexAccount codex => codex.LastErrorMessage,
            _ => null
        };

        if (string.IsNullOrEmpty(provider))
            return;
        if (string.IsNullOrWhiteSpace(msg))
        {
            await DisplayAlertAsync(LocalizationManager.Text("errors.update_failed_title"),
                LocalizationManager.Text("workspace.quota_unavailable"), LocalizationManager.Text("common.ok"));
            return;
        }

        var title = LocalizationManager.Text("errors.update_failed_title");
        var description = msg;
        var msgLower = msg.ToLowerInvariant();
        var staleCache = msgLower.Contains("invalid or zeroed quota data") || msgLower.Contains("all elements are null");
        var authenticationExpired = !staleCache && (
            account is CodexAccount { CliProfileId: not null } &&
                (msg == LocalizationManager.Text("errors.codex_cli_signed_out") ||
                 msg == LocalizationManager.Text("errors.codex_cli_wrong_account")) ||
            msgLower.Contains("invalid_grant") ||
            msgLower.Contains("authorization") ||
            msgLower.Contains("unauthorized") ||
            msgLower.Contains("authentication expired") ||
            msgLower.Contains("token expired") ||
            msgLower.Contains("session expired") ||
            msgLower.Contains("expired") ||
            msgLower.Contains("check session token") ||
            msgLower.Contains("no refresh token") ||
            msgLower.Contains("re-login"));

        if (staleCache)
        {
            title = LocalizationManager.Text("errors.stale_cache_title");
            description = LocalizationManager.Format("errors.stale_cache_detail", msg);
        }
        else if (authenticationExpired)
        {
            title = LocalizationManager.Text("errors.authentication_expired_title");
            description = LocalizationManager.Format("errors.authentication_expired_detail", provider, msg);
        }
        else if (msgLower.Contains("api error"))
        {
            title = LocalizationManager.Text("errors.api_server_title");
            description = LocalizationManager.Format("errors.api_server_detail", msg);
        }

        if (authenticationExpired)
        {
            using var promptReservation = _refresh.Operations.TryBegin();
            if (promptReservation == null) return;
            bool opensBrowser = account is CloudAccount or CodexAccount;
            var prompt = opensBrowser
                ? LocalizationManager.Format("login.browser_confirm_detail", account is CloudAccount ? "Antigravity" : provider)
                : LocalizationManager.Text("errors.reauthenticate_prompt");
            var shouldReauthenticate = await DisplayAlertAsync(
                title,
                $"{description}\n\n{prompt}",
                LocalizationManager.Text(opensBrowser ? "login.open_browser" : "common.reauthenticate"),
                LocalizationManager.Text("common.close"));

            if (shouldReauthenticate && promptReservation.Ready && account != null)
            {
                promptReservation.Dispose();
                await ReauthenticateAccountAsync(account);
            }
            return;
        }

        await DisplayAlertAsync(title, description, LocalizationManager.Text("common.ok"));
    }

    private async Task ReauthenticateAccountAsync(object account)
    {
        switch (account)
        {
#if MACCATALYST
            case CloudAccount cloud:
                await ConnectAgyAsync(cloud.id, browserConfirmed: true);
#else
            case CloudAccount cloud:
                await LoginWithGoogleAsync(cloud, browserConfirmed: true);
#endif
                break;
            case CodexAccount codex when !string.IsNullOrWhiteSpace(codex.email):
                await LoginViaCodexCliAsync(codex, browserConfirmed: true);
                break;
            case CodexAccount:
                await LoginViaCodexCliAsync(browserConfirmed: true);
                break;
        }
    }

    // Export/Import Logic
    private async void OnExportClicked(object? sender, EventArgs e)
    {
        DismissAccountMenu();
        if (!ProviderAvailability.AccountFiles) return;
        var providerTab = await SelectAccountFileProviderAsync();
        if (providerTab is null)
            return;

        try
        {
            var fileName = providerTab == AiProvider.Antigravity
                ? "AIUsageMonitor_accounts.json"
                : "AIUsageMonitor_codex_accounts.json";
            var json = _actions.Export(providerTab.Value);

            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
            var fileSaverResult = await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync(fileName, stream);
            
            if (fileSaverResult.IsSuccessful)
            {
                await DisplayAlertAsync(
                    LocalizationManager.Text("messages.export_success_title"),
                    LocalizationManager.Format("messages.export_saved", fileSaverResult.FilePath),
                    LocalizationManager.Text("common.ok"));
            }
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(
                LocalizationManager.Text("errors.export_failed_title"),
                ex.Message,
                LocalizationManager.Text("common.ok"));
        }
    }

    private async void OnImportClicked(object? sender, EventArgs e)
    {
        DismissAccountMenu();
        if (!ProviderAvailability.AccountFiles) return;
        using var request = _refresh.Operations.TryBegin();
        if (request == null || await SelectAccountFileProviderAsync() is not { } provider || !request.Ready)
            return;

        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = LocalizationManager.Text("import.picker_title"),
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    { DevicePlatform.WinUI, new[] { ".json" } }
                })
            });

            if (result != null)
            {
                var imported = await _actions.ImportAsync(request, provider, result.FullPath);
                if (imported == null || _refresh.Stopping) return;
                if (imported.ErrorKey != null)
                {
                    await ShowOperationErrorAsync(imported, LocalizationManager.Text("errors.import_failed_title"));
                    return;
                }
                _providerSnapshots.Clear();
                if (provider == AiProvider.Antigravity) UpdateDisplayIndices();
                else UpdateCodexDisplayIndices();
                NotifyStatsChanged();
                await DisplayAlertAsync(
                    LocalizationManager.Text("messages.import_success_title"),
                    LocalizationManager.Text("messages.accounts_imported"),
                    LocalizationManager.Text("common.ok"));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (_refresh.Stopping) return;
            await DisplayAlertAsync(
                LocalizationManager.Text("errors.import_failed_title"),
                LocalizationManager.Text("errors.import_failed_detail"),
                LocalizationManager.Text("common.ok"));
        }
    }

    private async Task<AiProvider?> SelectAccountFileProviderAsync()
    {
        var provider = await DisplayActionSheetAsync(
            LocalizationManager.Text("workspace.account_file_provider"),
            LocalizationManager.Text("common.cancel"), null,
            "Antigravity", "Codex");
        return provider switch
        {
            "Antigravity" => AiProvider.Antigravity,
            "Codex" => AiProvider.Codex,
            _ => null
        };
    }

    private void NotifyStatsChanged()
    {
        UpdateWorkspaceOverview();

        if (_refresh.Stopping || (!NotificationSettings.EnableSlackNotifications && !NotificationSettings.EnableScheduledAlerts))
            return;
        _accountDigestCoordinator.Schedule(BuildAccountDigestEntries);
    }

    private List<AccountDigestEntry> BuildAccountDigestEntries()
    {
        var entries = new List<AccountDigestEntry>();

        // Codex accounts
        int index = 0;
        foreach (var acc in CodexAccounts)
        {
            entries.Add(new AccountDigestEntry(
                Provider: "Codex",
                AccountName: $"Account {++index}",
                UsagePercent: 100 - acc.PrimaryRemainingPercent,
                IsAvailable: !acc.IsRateLimited && !acc.IsTrialExpired,
                ResetAt: acc.PrimaryResetAt
            ));
        }

        // Google accounts
        foreach (var (accountIndex, model, quota) in VisibleAntigravityQuotas())
        {
            entries.Add(new AccountDigestEntry(
                Provider: "Antigravity",
                AccountName: $"Account {accountIndex} / Model {model}",
                UsagePercent: (int)Math.Floor(100 - quota.RemainingPercent),
                IsAvailable: quota.RemainingPercent > 0,
                ResetAt: 0
            ));
        }

        return entries;
    }

    private void UpdateDisplayIndices()
    {
        _providerSnapshots.Clear();
        for (int i = 0; i < Accounts.Count; i++)
        {
            Accounts[i].DisplayIndex = i;
            Accounts[i].IsAnonymous = IsAnonymousMode;
        }
    }

    private void UpdateCodexDisplayIndices()
    {
        _providerSnapshots.Clear();
        for (int i = 0; i < CodexAccounts.Count; i++)
        {
            CodexAccounts[i].DisplayIndex = i;
            CodexAccounts[i].IsAnonymous = IsAnonymousMode;
        }
    }

    // Removed UpdateAccountData as it is now in GoogleRadarService

    internal async void OnOpenCodexSiteClicked(object? sender, EventArgs e)
    {
        await Microsoft.Maui.ApplicationModel.Launcher.OpenAsync("https://openai.com/codex/");
    }

    internal async void OnOpenGitHubSourceClicked(object? sender, EventArgs e)
    {
        await Microsoft.Maui.ApplicationModel.Launcher.OpenAsync("https://github.com/wenovaX/AIUsageMonitor");
    }

    internal async void OnOpenGitHubReleasesClicked(object? sender, EventArgs e)
    {
        await Microsoft.Maui.ApplicationModel.Launcher.OpenAsync("https://github.com/wenovaX/AIUsageMonitor/releases");
    }
    internal async void OnSlackTestClicked(object? sender, EventArgs e)
    {
        await _notificationService.SendTestAsync();
    }

    internal async void OnOpenSlackApiClicked(object? sender, EventArgs e)
    {
        try
        {
            await Launcher.Default.OpenAsync(new Uri("https://api.slack.com/apps"));
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to open Slack API page: {ex.Message}");
        }
    }

    internal async void OnScheduledTestClicked(object? sender, EventArgs e)
    {
        await _notificationService.SendScheduledTestAsync();
    }
}
