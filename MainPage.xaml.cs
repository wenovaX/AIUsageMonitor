using AIUsageMonitor.Models;
using AIUsageMonitor.Localization;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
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
    private readonly GoogleRadarService _googleRadar;
    private readonly AccountManagerService _accountManager;
    private readonly CodexAccountManagerService _codexAccountManager;
    private readonly CursorAccountManagerService _cursorAccountManager;
    private readonly CursorDbTokenService _cursorDbTokenService;
    private readonly OpenAIAuthService _openAIAuth;
    private readonly CodexApiService _codexApi;
    private readonly CodexCliService _codexCli;
    private bool _isCodexCliLoginRunning;
    private readonly CursorApiService _cursorApi;
    private readonly ApiProjectUsageService _apiProjects;
    private readonly PlatformManager _platformManager;
    private readonly TokenStorageService _tokenStorage;
    private readonly NotificationService _notificationService;
    private readonly AccountDigestCoordinator _accountDigestCoordinator;
    private readonly AccountFileService _accountFileService;
    private readonly WorkspaceHomeViewModel _workspaceHomeViewModel;
    private readonly Dictionary<string, MainPageTabView> _tabContentCache = new(StringComparer.Ordinal);
    private bool _isRemovingAccount;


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
            NotifyStatsChanged();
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

    private readonly RefreshCoordinator _refreshCoordinator;
#if WINDOWS
    private Microsoft.UI.Xaml.Window? _platformWindow;
#endif

    private bool _isLoginWaiting;
    public bool IsLoginWaiting
    {
        get => _isLoginWaiting;
        set { _isLoginWaiting = value; OnPropertyChanged(); }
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
            theme == NotificationSettings.ThemeCode ||
            Microsoft.Maui.Controls.Application.Current is not { } app)
            return;

        NotificationSettings.ThemeCode = theme;
        AppPalette.Apply(app, NotificationSettings.ThemeCode);
        NotificationSettings.RefreshStatusColors();
        UpdateWorkspaceNavigation();
        if (_tabContentCache.TryGetValue("Workspace", out var view) && view is WorkspaceHomeView home)
            home.ApplyTheme();
    }

    private CancellationTokenSource? _loginCts;
    private CancellationTokenSource? _backgroundRefreshCts;
    private bool _isCursorCredentialLoginWaiting;
    private bool _isShuttingDown;

    public bool IsCursorCredentialLoginWaiting
    {
        get => _isCursorCredentialLoginWaiting;
        set { _isCursorCredentialLoginWaiting = value; OnPropertyChanged(); }
    }

    public string CursorStoragePath => DocumentationPreview.Enabled
        ? @"C:\AIUsageMonitor\userdata\data" : _cursorAccountManager.StorageDirectory;
    public NotificationSettings NotificationSettings => _notificationService.Settings;

    public ObservableCollection<CloudAccount> Accounts => _accountManager.Accounts;
    public ObservableCollection<CodexAccount> CodexAccounts => _codexAccountManager.Accounts;
    public ObservableCollection<CursorAccount> CursorAccounts => _cursorAccountManager.Accounts;

    private bool _isMinimizedToTray = false;

    internal MainPage(
        PlatformManager platformManager,
        TokenStorageService tokenStorage,
        NotificationService notificationService,
        AccountDigestCoordinator accountDigestCoordinator,
        AccountFileService accountFileService,
        WorkspaceHomeViewModel workspaceHomeViewModel,
        AccountManagerService accountManager,
        CodexAccountManagerService codexAccountManager,
        CursorAccountManagerService cursorAccountManager,
        CursorDbTokenService cursorDbTokenService,
        OpenAIAuthService openAIAuth,
        CodexApiService codexApi,
        CodexCliService codexCli,
        CursorApiService cursorApi,
        GoogleRadarService googleRadar,
        ApiProjectUsageService apiProjects)
    {
        _platformManager = platformManager;
        _tokenStorage = tokenStorage;
        _notificationService = notificationService;
        _accountDigestCoordinator = accountDigestCoordinator;
        _accountFileService = accountFileService;
        _workspaceHomeViewModel = workspaceHomeViewModel;
        _accountManager = accountManager;
        _codexAccountManager = codexAccountManager;
        _cursorAccountManager = cursorAccountManager;
        _cursorDbTokenService = cursorDbTokenService;
        _openAIAuth = openAIAuth;
        _codexApi = codexApi;
        _codexCli = codexCli;
        _cursorApi = cursorApi;
        _googleRadar = googleRadar;
        _apiProjects = apiProjects;
        _refreshCoordinator = new RefreshCoordinator(NotificationSettings.MaxConcurrentRefreshes);
        _refreshCoordinator.ProviderIdle += SaveRefreshedProvider;
        _platformManager.Current.Exiting += StopRefreshAsync;
        NotificationSettings.PropertyChanged += OnNotificationSettingsPropertyChanged;
        Debug.WriteLine($"Refresh concurrency initialized. Max={NotificationSettings.MaxConcurrentRefreshes}");

        InitializeComponent();
        ShowAppCommand = new Command(() => OnShowAppFromTray(null, EventArgs.Empty));
        ExitAppCommand = new Command(() => OnExitAppFromTray(null, EventArgs.Empty));
        DoubleClickTrayIconCommand = new Command(() => OnShowAppFromTray(null, EventArgs.Empty));
        BindingContext = this;
        ShowTabContent(CurrentTab);
        HandlerChanged += OnHandlerChanged;
        Unloaded += OnUnloaded;
        
        Accounts.CollectionChanged += OnAccountsCollectionChanged;
        CodexAccounts.CollectionChanged += OnCodexAccountsCollectionChanged;
        CursorAccounts.CollectionChanged += OnCursorAccountsCollectionChanged;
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
        await Task.Delay(1500);
        if (Handler?.PlatformView is not FrameworkElement root || TabContentHost.Content is not WorkspaceHomeView workspace)
            return;
        await DocumentationPreview.CaptureAsync(root, "Workspace");
        await workspace.OpenPreviewDetailAsync();
        await Task.Delay(650);
        await DocumentationPreview.CaptureAsync(root, "Account-Details");
        CurrentTab = "Settings";
        await Task.Delay(750);
        await DocumentationPreview.CaptureAsync(root, "Guide-Settings");
        Microsoft.Maui.Controls.Application.Current?.Quit();
    }
#endif

    private void ShowTabContent(string tab)
    {
        if (TabContentHost is null)
            return;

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

        TabContentHost.Content = content;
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

    private void OnNotificationSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NotificationSettings.MaxConcurrentRefreshes))
            _refreshCoordinator.SetMaxConcurrency(NotificationSettings.MaxConcurrentRefreshes);
        if (e.PropertyName == nameof(NotificationSettings.EnableBackgroundRefresh) && !NotificationSettings.EnableBackgroundRefresh)
            _refreshCoordinator.CancelBackground();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ConfigurePlatformUi();
#if WINDOWS
        AttachWindowInputHandlers();
#endif
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        _platformManager.Current.Exiting -= StopRefreshAsync;
        _ = StopRefreshAsync();
        NotificationSettings.PropertyChanged -= OnNotificationSettingsPropertyChanged;
        Accounts.CollectionChanged -= OnAccountsCollectionChanged;
        CodexAccounts.CollectionChanged -= OnCodexAccountsCollectionChanged;
        CursorAccounts.CollectionChanged -= OnCursorAccountsCollectionChanged;
        _platformManager.Current.WindowVisibilityChanged -= OnPlatformWindowVisibilityChanged;
#if WINDOWS
        if (_platformWindow?.Content is UIElement rootElement)
        {
            DetachWindowInput(_platformWindow, rootElement);
        }
        _platformWindow = null;
#endif
    }

    private void ConfigurePlatformUi()
    {
        if (_isShuttingDown || DocumentationPreview.Enabled)
            return;

        _platformManager.Current.WindowVisibilityChanged -= OnPlatformWindowVisibilityChanged;
        _platformManager.Current.WindowVisibilityChanged += OnPlatformWindowVisibilityChanged;
        _platformManager.Current.ConfigureTrayIcon(TrayIcon, ShowAppCommand, ExitAppCommand, DoubleClickTrayIconCommand);
    }

    private void OnAccountsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isShuttingDown || e.Action == NotifyCollectionChangedAction.Move)
            return;

        UpdateWorkspaceOverview();
    }

    private void OnCodexAccountsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isShuttingDown || e.Action == NotifyCollectionChangedAction.Move)
            return;

        UpdateWorkspaceOverview();
    }

    private void OnCursorAccountsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isShuttingDown || e.Action == NotifyCollectionChangedAction.Move)
            return;

        NotifyStatsChanged();
    }

    internal void OnDecreaseRefreshConcurrencyClicked(object? sender, EventArgs e) =>
        NotificationSettings.MaxConcurrentRefreshes--;

    internal void OnIncreaseRefreshConcurrencyClicked(object? sender, EventArgs e) =>
        NotificationSettings.MaxConcurrentRefreshes++;

    private List<ModelQuotaInfo> GetAntigravityQuotasSnapshot()
    {
        return Accounts
            .ToList()
            .SelectMany(account =>
            {
                var hiddenModels = account.HiddenModels.ToHashSet(StringComparer.OrdinalIgnoreCase);
                return account.quotas
                    .ToList()
                    .Where(quota => !hiddenModels.Contains(quota.display_name));
            })
            .ToList();
    }

    private void OnShowAppFromTray(object? sender, EventArgs e)
    {
        _platformManager.Current.ShowMainWindow();
    }

    private void OnExitAppFromTray(object? sender, EventArgs e)
    {
        _platformManager.Current.ExitApplication();
    }

    private bool _isBrowserLoginPromptOpen;

    private async Task<bool> ConfirmBrowserLoginAsync(string provider)
    {
        if (_isBrowserLoginPromptOpen || _isShuttingDown || _loginCts is not null)
            return false;

        _isBrowserLoginPromptOpen = true;
        try
        {
            return await DisplayAlertAsync(
                LocalizationManager.Text("login.browser_confirm_title"),
                LocalizationManager.Format("login.browser_confirm_detail", provider),
                LocalizationManager.Text("login.open_browser"),
                LocalizationManager.Text("common.cancel"));
        }
        finally
        {
            _isBrowserLoginPromptOpen = false;
        }
    }

    private async Task LoginWithGoogleAsync(bool browserConfirmed = false)
    {
        if (!browserConfirmed && !await ConfirmBrowserLoginAsync("Antigravity"))
            return;
        if (_isShuttingDown || _loginCts is not null)
            return;

        using var login = new CancellationTokenSource();
        _loginCts = login;

        try
        {
            IsLoginWaiting = true;
            var authUrl = _googleRadar.GetAuthUrl();
            var code = await _googleRadar.ReceiveCodeAsync(authUrl, login.Token);
            if (string.IsNullOrEmpty(code)) return;
            
            var tokens = await _googleRadar.ExchangeCodeAsync(code);
            var userInfo = await _googleRadar.GetUserInfoAsync(tokens.access_token);
            var existing = Accounts.FirstOrDefault(item =>
                string.Equals(item.email, userInfo.email, StringComparison.OrdinalIgnoreCase));
            
            var account = new CloudAccount
            {
                email = userInfo.email,
                name = userInfo.name,
                avatar_url = userInfo.picture,
                refresh_token = tokens.refresh_token ?? existing?.refresh_token ?? "",
                access_token = tokens.access_token,
                provider = "google",
                IsAnonymous = IsAnonymousMode
            };

            async Task LoadAndSaveAsync()
            {
                await RefreshEnrollmentAsync(AiProvider.Antigravity, account, login.Token);
                login.Token.ThrowIfCancellationRequested();
                _accountManager.AddOrUpdateAccount(account);
                await _accountManager.SaveAccountsAsync();
            }

            if (existing is null)
                await LoadAndSaveAsync();
            else
                await _refreshCoordinator.RunExclusiveAsync(new(AiProvider.Antigravity, existing.id), LoadAndSaveAsync);
            UpdateDisplayIndices();
            NotifyStatsChanged();
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine("Google login cancelled by user.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Login Error: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_loginCts, login))
            {
                _loginCts = null;
                IsLoginWaiting = false;
            }
        }
    }

    private async Task LoginViaCodexCliAsync(CodexAccount? existing = null, bool browserConfirmed = false)
    {
        if (_isShuttingDown || _isCodexCliLoginRunning || _isRemovingAccount)
            return;
        if (!browserConfirmed && !await ConfirmBrowserLoginAsync("Codex"))
            return;
        if (_isShuttingDown || _isCodexCliLoginRunning || _isRemovingAccount || _loginCts is not null)
            return;

        _isCodexCliLoginRunning = true;
        var profileId = existing?.CliProfileId ?? Guid.NewGuid();
        var isNewProfile = existing?.CliProfileId is null;
        var committed = false;
        using var login = new CancellationTokenSource();
        _loginCts = login;
        IsLoginWaiting = true;
        CodexAccount? connected = null;

        async Task AuthenticateAndSaveAsync()
        {
            var identity = await _codexCli.LoginAsync(profileId, login.Token);
            login.Token.ThrowIfCancellationRequested();
            if (existing is not null && !string.Equals(existing.email, identity.Email, StringComparison.OrdinalIgnoreCase))
                throw new CodexCliAuthenticationException("errors.codex_cli_wrong_account");

            var matching = CodexAccounts.FirstOrDefault(account =>
                string.Equals(account.email, identity.Email, StringComparison.OrdinalIgnoreCase));
            if (isNewProfile && matching?.CliProfileId is not null)
                throw new InvalidOperationException(LocalizationManager.Text("errors.codex_cli_duplicate"));

            var account = existing ?? matching ?? new CodexAccount
            {
                name = identity.Email.Split('@')[0],
                email = identity.Email,
                IsAnonymous = IsAnonymousMode
            };
            async Task SaveProfileAsync()
            {
                login.Token.ThrowIfCancellationRequested();
                account.CliProfileId = profileId;
                account.login_method = "cli";
                account.plan_type = identity.Plan;
                account.access_token = string.Empty;
                account.refresh_token = string.Empty;
                if (existing is null && matching is null)
                    _codexAccountManager.AddOrUpdateAccount(account);
                await _codexAccountManager.SaveAccountsAsync();
                committed = true;
                connected = account;
                if (matching is not null && isNewProfile)
                    await _tokenStorage.RemoveTokensAsync(matching.id);
            }

            if (existing is null && matching is not null)
                await _refreshCoordinator.RunExclusiveAsync(new(AiProvider.Codex, matching.id), SaveProfileAsync);
            else
                await SaveProfileAsync();
        }

        try
        {
            if (existing is null)
                await AuthenticateAndSaveAsync();
            else
                await _refreshCoordinator.RunExclusiveAsync(new(AiProvider.Codex, existing.id), AuthenticateAndSaveAsync);

            UpdateCodexDisplayIndices();
            IsLoginWaiting = false;
            if (connected is not null)
                await RefreshStoredAccountAsync(AiProvider.Codex, connected, RefreshPriority.Manual);
        }
        catch (OperationCanceledException) when (login.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            IsLoginWaiting = false;
            if (!_isShuttingDown)
                await DisplayAlertAsync(LocalizationManager.Text("login.add_codex_title"), ex.Message,
                    LocalizationManager.Text("common.ok"));
        }
        finally
        {
            if (ReferenceEquals(_loginCts, login))
            {
                _loginCts = null;
                IsLoginWaiting = false;
            }
            if (isNewProfile && !committed)
            {
                try { await _codexCli.LogoutAsync(profileId); }
                catch (Exception ex) { Log.Error("Codex CLI profile cleanup failed", ex); }
            }
            _isCodexCliLoginRunning = false;
        }
    }

    private async Task PromptAddCursorAccount()
    {
        if (_isShuttingDown || IsCursorCredentialLoginWaiting)
            return;
        IsCursorCredentialLoginWaiting = true;
        try
        {
            Trace.WriteLine("[Cursor] Add Current Account clicked.");
            if (string.IsNullOrWhiteSpace(_cursorDbTokenService.FindCursorDbPath()))
            {
                Trace.WriteLine("[Cursor] Add aborted: DB unavailable.");
                var openWebsite = await DisplayAlertAsync(
                    LocalizationManager.Text("errors.cursor_not_detected_title"),
                    LocalizationManager.Text("errors.cursor_not_ready"),
                    LocalizationManager.Text("cursor.open_homepage"),
                    LocalizationManager.Text("common.close"));
                if (openWebsite)
                    await Launcher.Default.OpenAsync("https://cursor.com/");
                return;
            }

            var session = await _cursorDbTokenService.TryReadCurrentSessionAsync();
            Trace.WriteLine($"[Cursor] Session read result: success={session.Success}, db={session.DbPath}, msg={session.Message}");
            if (!session.Success || string.IsNullOrWhiteSpace(session.SessionToken))
                throw new Exception(LocalizationManager.Format("errors.cursor_session_unavailable", session.Message));

            var account = new CursorAccount
            {
                name = GetNextCursorDefaultName(),
                email = string.Empty,
                session_token = session.SessionToken
            };

            async Task SaveCursorAccountAsync()
            {
                if (_isShuttingDown)
                    throw new OperationCanceledException();
                _cursorAccountManager.AddOrUpdateAccount(account);
                await _cursorAccountManager.SaveAccountsAsync();
            }

            var existing = _cursorAccountManager.FindMatchingAccount(account);
            if (existing is not null)
            {
                await _refreshCoordinator.RunExclusiveAsync(new(AiProvider.Cursor, existing.id), async () =>
                {
                    await RefreshEnrollmentAsync(AiProvider.Cursor, account, CancellationToken.None);
                    await SaveCursorAccountAsync();
                });
            }
            else
            {
                await RefreshEnrollmentAsync(AiProvider.Cursor, account, CancellationToken.None);
                var matched = _cursorAccountManager.FindMatchingAccount(account);
                if (matched is null)
                    await SaveCursorAccountAsync();
                else
                    await _refreshCoordinator.RunExclusiveAsync(new(AiProvider.Cursor, matched.id), SaveCursorAccountAsync);
            }
            NotifyStatsChanged();
            Trace.WriteLine($"[Cursor] Account added/updated. email={account.email}, id={account.id}");
            await DisplayAlertAsync(
                LocalizationManager.Text("messages.cursor_account_added_title"),
                LocalizationManager.Text("messages.cursor_account_added"),
                LocalizationManager.Text("common.ok"));
        }
        catch (OperationCanceledException) when (_isShuttingDown)
        {
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Cursor] Add failed: {ex}");
            await DisplayAlertAsync(
                LocalizationManager.Text("errors.cursor_login_failed_title"),
                LocalizationManager.Format("errors.cursor_login_failed_detail", ex.Message),
                LocalizationManager.Text("common.ok"));
        }
        finally
        {
            IsCursorCredentialLoginWaiting = false;
        }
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

    internal async void OnOpenCursorStorageFolderClicked(object? sender, EventArgs e)
    {
        try
        {
#if WINDOWS
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = _cursorAccountManager.StorageDirectory,
                UseShellExecute = true
            });
#else
            await Launcher.Default.OpenAsync(new OpenFileRequest
            {
                File = new ReadOnlyFile(_cursorAccountManager.StorageDirectory)
            });
#endif
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(
                LocalizationManager.Text("errors.open_folder_failed_title"),
                ex.Message,
                LocalizationManager.Text("common.ok"));
        }
    }

    private string GetNextCursorDefaultName()
    {
        var index = 1;
        var existing = CursorAccounts
            .Select(a => a.name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        while (existing.Contains($"user-{index}"))
            index++;

        return $"user-{index}";
    }

    private void OnCancelLoginClicked(object? sender, EventArgs e)
    {
        _loginCts?.Cancel();
        IsLoginWaiting = false;
    }

    private async void OnRefreshAllClicked(object? sender, EventArgs e)
    {
        DismissAccountMenu();
        await RefreshAllAsync(RefreshPriority.Manual);
    }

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

    private void OnWindowKeyDown(object sender, KeyRoutedEventArgs e)
    {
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
            (workspace.DismissCardMenu() || workspace.DismissViewOptions() || workspace.DismissDetails())))
        {
            e.Handled = true;
            return;
        }

    }
#endif

    // NEW: Token refresh semaphore (single token refresh at a time)
    // Scheduler Cts per account to allow cancellation/rescheduling
    private async Task UpdateCodexAccountData(CodexAccount account, CancellationToken cancellationToken)
    {
        try
        {
            var usage = account.CliProfileId is { } profileId
                ? await _codexCli.ReadUsageAsync(profileId, account.email, cancellationToken)
                : await _codexApi.FetchUsageAsync(account.access_token,
                    string.IsNullOrEmpty(account.account_id) ? null : account.account_id, cancellationToken);

            if (usage != null)
            {
                // Global validation check: Ensure the response isn't completely empty
                if (usage.RateLimit?.PrimaryWindow == null && usage.RateLimit?.SecondaryWindow == null && usage.Credits == null)
                {
                    throw new Exception("Received suspiciously invalid usage data (all elements are null).");
                }

                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!string.IsNullOrEmpty(usage.PlanType))
                        account.plan_type = usage.PlanType;
                    if (!string.IsNullOrWhiteSpace(usage.AccountId))
                        account.account_id = usage.AccountId;

                    var (primaryWindow, secondaryWindow) = NormalizeWindows(
                        usage.RateLimit?.PrimaryWindow, usage.RateLimit?.SecondaryWindow);
                    account.PrimaryWindowSeconds = primaryWindow?.LimitWindowSeconds;
                    account.SecondaryWindowSeconds = secondaryWindow?.LimitWindowSeconds;
                    account.PrimaryResetAt = primaryWindow?.ResetAt ?? 0;
                    account.SecondaryResetAt = secondaryWindow?.ResetAt ?? 0;
                    account.primaryUsedPercent = primaryWindow?.UsedPercent ?? 0;
                    account.secondaryUsedPercent = secondaryWindow?.UsedPercent ?? 0;
                    account.primaryWindowLabel = CodexApiService.FormatWindowName(primaryWindow?.LimitWindowSeconds ?? 0);
                    account.secondaryWindowLabel = secondaryWindow is null
                        ? string.Empty : CodexApiService.FormatWindowName(secondaryWindow.LimitWindowSeconds);
                    account.primaryResetDescription = primaryWindow is null
                        ? string.Empty : CodexApiService.FormatResetTime(primaryWindow.ResetAt);
                    account.secondaryResetDescription = secondaryWindow is null
                        ? string.Empty : CodexApiService.FormatResetTime(secondaryWindow.ResetAt);

                    account.CreditsStale = usage.Credits?.GetBalance() is null;
                    if (usage.Credits != null)
                    {
                        account.has_credits = usage.Credits.HasCredits;
                        account.unlimited_credits = usage.Credits.Unlimited;
                        var balance = usage.Credits.GetBalance();
                        if (balance.HasValue) { account.credits = balance.Value; account.CreditsCheckedAt = DateTimeOffset.UtcNow; }
                    }

                    if (usage.Promo != null && !string.IsNullOrWhiteSpace(usage.Promo.Message))
                    {
                        account.PromoMessage = usage.Promo.Message;
                    }
                    else
                    {
                        account.PromoMessage = string.Empty;
                    }

                    // 3. Handle Trial Expiration (Detect if access is revoked via Promo Message)
                    account.PromoMessage = usage.Promo?.Message ?? "";
                    if (!string.IsNullOrEmpty(account.PromoMessage) && 
                        (account.PromoMessage.Contains("To continue using Codex", StringComparison.OrdinalIgnoreCase) ||
                         account.PromoMessage.Contains("start a free trial of Plus", StringComparison.OrdinalIgnoreCase)))
                    {
                        account.IsTrialExpired = true;
                        // Force usage to 100% if trial is expired
                        account.primaryUsedPercent = 100;
                    }
                    else
                    {
                        account.IsTrialExpired = false;
                    }

                    account.last_updated = DateTime.Now;
                    var resetDate = (usage.RateLimit?.PrimaryWindow?.ResetAt ?? 0);
                    var resetDateStr = resetDate > 0 ? CodexApiService.FormatResetDate(resetDate) : "—";
                    Log.Info($"Update Completed: {account.name} | Usage: {account.primaryUsedPercent}% ({account.primaryWindowLabel}) | Reset: {account.primaryResetDescription} ({resetDateStr}) | [Current Local Time: {DateTime.Now:MM/dd HH:mm:ss}]");

                });
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Codex update error for {account.name}", ex);
            throw;
        }
    }

    private async Task UpdateCursorAccountData(CursorAccount account, CancellationToken cancellationToken = default)
    {
        Log.Info($"[Cursor] Update start. name={account.name}, email={account.email}, hasSession={!string.IsNullOrWhiteSpace(account.session_token)}, hasLoginId={!string.IsNullOrWhiteSpace(account.login_email)}");
        (string? Email, int Used, int Limit, DateTime? ResetDate) result;
        (double Percent, string ComposerName)? contextUsage = null;
        string? refreshedSession = null;

        if (!string.IsNullOrWhiteSpace(account.login_email) &&
            !string.IsNullOrWhiteSpace(account.login_password))
        {
            var credentialResult = await _cursorApi.FetchMonthlyUsageWithCredentialsAsync(account.login_email, account.login_password, cancellationToken);
            result = (credentialResult.Email, credentialResult.Used, credentialResult.Limit, credentialResult.ResetDate);
            refreshedSession = credentialResult.SessionToken;
        }
        else
        {
            if (account.session_token.Contains("%3A%3A", StringComparison.OrdinalIgnoreCase))
            {
                contextUsage = await _cursorDbTokenService.TryReadContextUsageAsync(cancellationToken);
            }

            result = await _cursorApi.FetchMonthlyUsageAsync(account.session_token, cancellationToken);
        }

        Log.Info($"[Cursor] Update fetched. apiEmail={(result.Email ?? "N/A")}, used={result.Used}, limit={result.Limit}");

        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(refreshedSession))
                account.session_token = refreshedSession;
            if (!string.IsNullOrWhiteSpace(result.Email))
            {
                account.email = result.Email!;
            }
            else if (string.IsNullOrWhiteSpace(account.email))
            {
                var userId = ExtractCursorUserId(account.session_token);
                if (!string.IsNullOrWhiteSpace(userId))
                {
                    account.email = userId;
                }
            }
            account.monthly_used = result.Used;
            account.monthly_limit = result.Limit <= 0 ? 500 : result.Limit;
            account.monthly_reset_date = result.ResetDate;
            ApplyCursorContextUsage(account, contextUsage, result.ResetDate);
            account.last_updated = DateTime.Now;

        });
    }

    private static void ApplyCursorContextUsage(
        CursorAccount account,
        (double Percent, string ComposerName)? contextUsage,
        DateTime? resetDate)
    {
        var now = DateTime.UtcNow;
        var existingResetUtc = account.context_reset_date?.ToUniversalTime();
        var incomingResetUtc = resetDate?.ToUniversalTime();

        if (existingResetUtc.HasValue && now >= existingResetUtc.Value)
        {
            account.context_usage_percent = 0;
            account.context_composer_name = string.Empty;
            account.context_bottom_hit = false;
        }

        if (incomingResetUtc.HasValue)
        {
            account.context_reset_date = incomingResetUtc.Value;
        }

        if (contextUsage is null)
            return;

        var sameResetWindow =
            existingResetUtc.HasValue &&
            incomingResetUtc.HasValue &&
            Math.Abs((existingResetUtc.Value - incomingResetUtc.Value).TotalMinutes) < 1;

        var incomingPercent = Math.Clamp(contextUsage.Value.Percent, 0, 100);
        if (!sameResetWindow || incomingPercent >= account.context_usage_percent)
        {
            account.context_usage_percent = incomingPercent;
            account.context_composer_name = contextUsage.Value.ComposerName;
        }

        if (account.context_usage_percent >= 99.5)
        {
            account.context_bottom_hit = true;
        }
    }

    private static string? ExtractCursorUserId(string sessionToken)
    {
        if (string.IsNullOrWhiteSpace(sessionToken))
            return null;
        var sep = sessionToken.IndexOf("%3A%3A", StringComparison.OrdinalIgnoreCase);
        if (sep <= 0)
            return null;
        return sessionToken[..sep];
    }

    private static (CodexApiService.WindowSnapshot? Shorter, CodexApiService.WindowSnapshot? Longer) NormalizeWindows(
        CodexApiService.WindowSnapshot? primary, CodexApiService.WindowSnapshot? secondary)
    {
        if (primary is null)
            return (secondary, null);

        if (secondary is { LimitWindowSeconds: > 0 } &&
            primary.LimitWindowSeconds > secondary.LimitWindowSeconds)
            return (secondary, primary);

        return (primary, secondary);
    }

    private async Task ShowAccountErrorAsync(object? account)
    {
        var provider = account switch
        {
            CloudAccount => "Antigravity",
            CodexAccount => "Codex",
            CursorAccount => "Cursor",
            _ => string.Empty
        };
        var msg = account switch
        {
            CloudAccount cloud => cloud.LastErrorMessage,
            CodexAccount codex => codex.LastErrorMessage,
            CursorAccount cursor => cursor.LastErrorMessage,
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
            bool opensBrowser = account is CloudAccount or CodexAccount;
            var prompt = opensBrowser
                ? LocalizationManager.Format("login.browser_confirm_detail", account is CloudAccount ? "Antigravity" : provider)
                : LocalizationManager.Text("errors.reauthenticate_prompt");
            var shouldReauthenticate = await DisplayAlertAsync(
                title,
                $"{description}\n\n{prompt}",
                LocalizationManager.Text(opensBrowser ? "login.open_browser" : "common.reauthenticate"),
                LocalizationManager.Text("common.close"));

            if (shouldReauthenticate && account is not null)
                await ReauthenticateAccountAsync(account);
            return;
        }

        await DisplayAlertAsync(title, description, LocalizationManager.Text("common.ok"));
    }

    private async Task ReauthenticateAccountAsync(object account)
    {
        switch (account)
        {
            case CloudAccount:
                await LoginWithGoogleAsync(browserConfirmed: true);
                break;
            case CodexAccount codex when !string.IsNullOrWhiteSpace(codex.email):
                await LoginViaCodexCliAsync(codex, browserConfirmed: true);
                break;
            case CodexAccount:
                await LoginViaCodexCliAsync(browserConfirmed: true);
                break;
            case CursorAccount:
                await PromptAddCursorAccount();
                break;
        }
    }

    // Export/Import Logic
    private async void OnExportClicked(object? sender, EventArgs e)
    {
        DismissAccountMenu();
        var providerTab = await SelectAccountFileProviderAsync();
        if (providerTab is null)
            return;

        try
        {
            var fileName = providerTab == AiProvider.Antigravity
                ? "AIUsageMonitor_accounts.json"
                : providerTab == AiProvider.Cursor
                ? "AIUsageMonitor_cursor_accounts.json"
                : "AIUsageMonitor_codex_accounts.json";
            var json = _accountFileService.Export(providerTab.Value);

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
        if (await SelectAccountFileProviderAsync() is not { } provider)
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
                await _refreshCoordinator.RunExclusiveAsync(new(provider, null), async () =>
                {
                    await _accountFileService.ImportAsync(provider, result.FullPath);
                    if (provider == AiProvider.Antigravity)
                        UpdateDisplayIndices();
                    else if (provider == AiProvider.Codex)
                        UpdateCodexDisplayIndices();
                });
                NotifyStatsChanged();
                if (_isShuttingDown)
                    return;
                await DisplayAlertAsync(
                    LocalizationManager.Text("messages.import_success_title"),
                    LocalizationManager.Text("messages.accounts_imported"),
                    LocalizationManager.Text("common.ok"));
            }
        }
        catch (OperationCanceledException) when (_isShuttingDown)
        {
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(
                LocalizationManager.Text("errors.import_failed_title"),
                ex.Message,
                LocalizationManager.Text("common.ok"));
        }
    }

    private async Task<AiProvider?> SelectAccountFileProviderAsync()
    {
        var provider = await DisplayActionSheetAsync(
            LocalizationManager.Text("workspace.account_file_provider"),
            LocalizationManager.Text("common.cancel"), null,
            "Antigravity", "Codex", "Cursor");
        return provider switch
        {
            "Antigravity" => AiProvider.Antigravity,
            "Codex" => AiProvider.Codex,
            "Cursor" => AiProvider.Cursor,
            _ => null
        };
    }

    private void NotifyStatsChanged()
    {
        UpdateWorkspaceOverview();

        if (_isShuttingDown || (!NotificationSettings.EnableSlackNotifications && !NotificationSettings.EnableScheduledAlerts))
            return;
        _accountDigestCoordinator.Schedule(BuildAccountDigestEntries);
    }

    private List<AccountDigestEntry> BuildAccountDigestEntries()
    {
        var entries = new List<AccountDigestEntry>();

        // Codex accounts
        foreach (var acc in CodexAccounts)
        {
            entries.Add(new AccountDigestEntry(
                Provider: "Codex",
                AccountName: acc.email ?? "Unknown",
                UsagePercent: 100 - acc.PrimaryRemainingPercent,
                IsAvailable: !acc.IsRateLimited && !acc.IsTrialExpired,
                ResetAt: acc.PrimaryResetAt
            ));
        }

        // Cursor accounts
        foreach (var acc in CursorAccounts)
        {
            long cursorResetAt = acc.context_reset_date.HasValue
                ? new DateTimeOffset(acc.context_reset_date.Value).ToUnixTimeSeconds()
                : 0;
            entries.Add(new AccountDigestEntry(
                Provider: "Cursor",
                AccountName: acc.email ?? "Unknown",
                UsagePercent: acc.MonthlyUsedPercent,
                IsAvailable: acc.context_usage_percent < 99.5,
                ResetAt: cursorResetAt
            ));
        }

        // Google accounts
        foreach (var quota in GetAntigravityQuotasSnapshot())
        {
            entries.Add(new AccountDigestEntry(
                Provider: "Antigravity",
                AccountName: quota.display_name ?? "Unknown",
                UsagePercent: (int)Math.Floor(100 - quota.RemainingPercent),
                IsAvailable: quota.RemainingPercent > 0,
                ResetAt: 0
            ));
        }

        return entries;
    }

    private void UpdateDisplayIndices()
    {
        for (int i = 0; i < Accounts.Count; i++)
        {
            Accounts[i].DisplayIndex = i;
            Accounts[i].IsAnonymous = IsAnonymousMode;
        }
    }

    private void UpdateCodexDisplayIndices()
    {
        for (int i = 0; i < CodexAccounts.Count; i++)
        {
            CodexAccounts[i].DisplayIndex = i;
            CodexAccounts[i].IsAnonymous = IsAnonymousMode;
        }
    }

    // Removed UpdateAccountData as it is now in GoogleRadarService

    private async Task RemoveAccountWithConfirmationAsync<TAccount>(
        string accountId,
        IEnumerable<TAccount> accounts,
        Func<TAccount, string> getId,
        Func<TAccount, string> getDisplayName,
        Func<TAccount, string> getDisplayEmail,
        AiProvider provider,
        Func<string, Task> removeAccount,
        Action? afterRemove = null)
    {
        if (_isRemovingAccount)
            return;

        _isRemovingAccount = true;
        try
        {
            var account = accounts.FirstOrDefault(item => getId(item) == accountId);
            if (account is null)
                return;

            var displayName = getDisplayName(account);
            var displayEmail = getDisplayEmail(account);
            var accountLabel = string.IsNullOrWhiteSpace(displayEmail)
                ? displayName
                : $"{displayName}\n{displayEmail}";

            if (!await DisplayAlertAsync(
                    LocalizationManager.Text("account.remove.confirm_title"),
                    LocalizationManager.Format("account.remove.confirm_message", provider.Label(), accountLabel),
                    LocalizationManager.Text("common.yes"),
                    LocalizationManager.Text("common.no")))
                return;

            await _refreshCoordinator.RunExclusiveAsync(new RefreshKey(provider, accountId),
                () => removeAccount(accountId));
            afterRemove?.Invoke();
            NotifyStatsChanged();
        }
        catch (OperationCanceledException) when (_isShuttingDown)
        {
        }
        finally
        {
            _isRemovingAccount = false;
        }
    }

    private Task ConfirmRemoveCodexAccountAsync(string id) =>
        _isCodexCliLoginRunning ? Task.CompletedTask : RemoveAccountWithConfirmationAsync(
                id,
                CodexAccounts,
                account => account.id,
                account => account.DisplayName,
                account => account.DisplayEmail,
                AiProvider.Codex,
                RemoveCodexAccountAsync,
                UpdateCodexDisplayIndices);

    private async Task RemoveCodexAccountAsync(string id)
    {
        var account = CodexAccounts.FirstOrDefault(item => item.id == id);
        if (account?.CliProfileId is { } profileId)
        {
            try
            {
                await _codexCli.LogoutAsync(profileId);
            }
            catch (Exception ex)
            {
                await DisplayAlertAsync(LocalizationManager.Text("account.remove.confirm_title"), ex.Message,
                    LocalizationManager.Text("common.ok"));
                return;
            }
        }

        await _codexAccountManager.RemoveAccountAsync(id);
    }

    private Task ConfirmRemoveCursorAccountAsync(string id) =>
        RemoveAccountWithConfirmationAsync(
                id,
                CursorAccounts,
                account => account.id,
                account => account.DisplayName,
                account => account.DisplayEmail,
                AiProvider.Cursor,
                _cursorAccountManager.RemoveAccountAsync);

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
