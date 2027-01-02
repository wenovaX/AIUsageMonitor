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

namespace AIUsageMonitor;

public partial class MainPage : ContentPage
{
    private readonly AccountManagerService _accountManager;
    private readonly CodexAccountManagerService _codexAccountManager;
    private readonly CodexCliService _codexCli;
    private readonly PlatformManager _platformManager;
    private readonly IMainPagePlatform _pagePlatform;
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
            if (!_pagePlatform.UsesMenuBar) NotifyStatsChanged();
        }
    }

    private bool _isAnonymousMode;
    public bool IsAnonymousMode
    {
        get => _isAnonymousMode;
        set 
        { 
            _isAnonymousMode = value; 
            if (IsLoginWaiting) UpdateLoginTarget();
            OnPropertyChanged(); 
            
            // Sync with all accounts
            foreach (var acc in Accounts) acc.IsAnonymous = _isAnonymousMode;
            foreach (var acc in CodexAccounts) acc.IsAnonymous = _isAnonymousMode;
#if MAC_PERSONAL || WINDOWS_PROJECTS
            if (_tabContentCache.GetValueOrDefault("Projects") is ProjectsTabView tab) tab.InvalidateCards();
#endif
            RenderWorkspaceOverview();
        }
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

    private IRefreshableAccount? _loginTarget;
    private bool _isLoginWaiting;
    public bool IsLoginWaiting
    {
        get => _isLoginWaiting;
        private set
        {
            if (value) ClearLoginNotice();
            else _loginTarget = null;
            UpdateLoginTarget();
            _isLoginWaiting = value;
            OnPropertyChanged();
        }
    }

    private void BeginLoginWait(IRefreshableAccount? target)
    {
        _loginTarget = target;
        IsLoginWaiting = true;
    }

    private void UpdateLoginTarget()
    {
        // The sidebar can still toggle privacy while the browser is open.
        var target = _loginTarget;
        string? name = null, email = null;
        if (target is CloudAccount or CodexAccount)
        {
            var provider = target is CodexAccount ? AiProvider.Codex : AiProvider.Antigravity;
            var card = ReadProviderAccounts().FirstOrDefault(a => a.Provider == provider && a.Id == target.id);
            if (card != null)
            {
                var label = IsAnonymousMode ? target switch
                {
                    CloudAccount cloud => cloud.GetDisplayName(true, cloud.DisplayIndex),
                    CodexAccount codex => codex.GetDisplayName(true, codex.DisplayIndex),
                    _ => ""
                } : _workspaceHomeViewModel.DisplayName(card);
                email = IsAnonymousMode ? null : card.Email;
                name = string.Equals(label, email, StringComparison.OrdinalIgnoreCase)
                    ? provider.Label() : $"{provider.Label()} · {label}";
            }
        }
        LoginWaitingDetail.Text = LocalizationManager.Text(name == null ? "login.waiting_detail" : "login.waiting_account");
        LoginTargetName.Text = name;
        LoginTargetEmail.Text = email;
        LoginTargetEmail.IsVisible = email != null;
        LoginTarget.IsVisible = name != null;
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
        LoginNoticeCheck.Opacity = messageKey == "workspace.terminal_refresh_deferred" ? 0 : 1;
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
#if MAC_PERSONAL || WINDOWS_PROJECTS
        if (_tabContentCache.GetValueOrDefault("Projects") is ProjectsTabView projects)
            projects.InvalidateCards();
#endif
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
        _pagePlatform = new MainPagePlatform(this);
        _notificationService = notificationService;
        _accountDigestCoordinator = accountDigestCoordinator;
        _actions = actions;
        _workspaceHomeViewModel = workspaceHomeViewModel;
        _accountManager = accountManager;
        _codexAccountManager = codexAccountManager;
        _codexCli = codexCli;
        _directory = directory;
        _refresh = new RefreshSession(_directory, _providerSnapshots, refreshProviders,
            NotificationSettings.MaxConcurrentRefreshes, menuBar: _pagePlatform.UsesMenuBar,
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
#if MAC_PERSONAL || WINDOWS_PROJECTS
        var projects = new WorkspaceNavButton
        {
            Text = LocalizationManager.Text("projects.nav"), CommandParameter = "Projects", HeightRequest = 42, FontSize = 15,
            Style = (Microsoft.Maui.Controls.Style)Microsoft.Maui.Controls.Application.Current!.Resources["WorkspaceNavButtonStyle"]
        };
        projects.Clicked += OnWorkspaceNavigationClicked;
        PrimaryNavigation.Add(projects);
#endif
        _pagePlatform.PrepareLayout();
        ShowAppCommand = new Command(() => OnShowAppFromTray(null, EventArgs.Empty));
        ExitAppCommand = new Command(() => OnExitAppFromTray(null, EventArgs.Empty));
        DoubleClickTrayIconCommand = new Command(() => OnShowAppFromTray(null, EventArgs.Empty));
        BindingContext = this;
        ShowTabContent(CurrentTab);
        HandlerChanged += OnHandlerChanged;
        Unloaded += OnUnloaded;
        _pagePlatform.ObserveLoad();

        Accounts.CollectionChanged += OnAccountsCollectionChanged;
        CodexAccounts.CollectionChanged += OnCodexAccountsCollectionChanged;
        UpdateDisplayIndices();
        if (!DocumentationPreview.Enabled)
            Loaded += OnInitialLoad;
    }

    private MainPageTabView GetTabContent(string tab)
    {
        if (!_tabContentCache.TryGetValue(tab, out var content))
        {
            content = tab switch
            {
                "Workspace" => new WorkspaceHomeView(_workspaceHomeViewModel),
#if MAC_PERSONAL || WINDOWS_PROJECTS
                "Projects" => new ProjectsTabView(this),
#endif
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

    private void OnHandlerChanged(object? sender, EventArgs e) => ConfigurePlatformUi();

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
        _pagePlatform.OnSettingsChanged(e.PropertyName);
        if (e.PropertyName is nameof(NotificationSettings.RefreshIntervalMinutes) or nameof(NotificationSettings.EnableBackgroundRefresh))
            _refresh.Configure(NotificationSettings.EnableBackgroundRefresh, NotificationSettings.RefreshIntervalMinutes);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ConfigurePlatformUi();
    }

    private async void OnUnloaded(object? sender, EventArgs e)
    {
        ClearLoginNotice();
        _pagePlatform.BeforeShutdown();
        try { await StopRefreshAsync(); }
        catch (Exception ex) { Log.Error("Unable to finish refresh shutdown", ex); }
        _platformManager.Current.Exiting -= StopRefreshAsync;
        _notificationService.SaveFailed -= OnSettingsSaveFailed;
        NotificationSettings.PropertyChanged -= OnNotificationSettingsPropertyChanged;
        Accounts.CollectionChanged -= OnAccountsCollectionChanged;
        CodexAccounts.CollectionChanged -= OnCodexAccountsCollectionChanged;
        _platformManager.Current.WindowVisibilityChanged -= OnPlatformWindowVisibilityChanged;
        _pagePlatform.AfterShutdown();
    }

    private void ConfigurePlatformUi()
    {
        // A late HandlerChanged must not reattach input after shutdown.
        if (_refresh.Stopping) return;
        bool interactive = !DocumentationPreview.Enabled;
        if (interactive)
        {
            _platformManager.Current.WindowVisibilityChanged -= OnPlatformWindowVisibilityChanged;
            _platformManager.Current.WindowVisibilityChanged += OnPlatformWindowVisibilityChanged;
        }
        _pagePlatform.ConnectWindow(interactive);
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

    private static string LoginPromptKey(object? account) => account is CodexAccount { CliProfileId: not null }
        ? "login.codex_relogin_detail" : "login.browser_confirm_detail";

    private Task ShowOperationErrorAsync(AccountResult result, string title) =>
        result.ErrorKey is string key && !_refresh.Stopping
            ? DisplayAlertAsync(title, LocalizationManager.Text(key), LocalizationManager.Text("common.ok"))
            : Task.CompletedTask;

#if !MACCATALYST
    private Task LoginWithGoogleAsync(CloudAccount? existing = null, bool browserConfirmed = false) =>
        LoginAsync(AiProvider.Antigravity, existing, browserConfirmed, request =>
            _actions.ConnectGoogleAsync(request, existing, IsAnonymousMode), offerAgy: existing == null);
#endif

    private Task LoginViaCodexCliAsync(CodexAccount? existing = null, bool browserConfirmed = false) =>
        LoginAsync(AiProvider.Codex, existing, browserConfirmed, request =>
            _actions.ConnectCodexAsync(request, existing, IsAnonymousMode));

    private async Task LoginAsync(AiProvider provider, IRefreshableAccount? target, bool browserConfirmed,
        Func<AccountOperations.Request, Task<AccountResult?>> connect, bool offerAgy = false)
    {
        int visit = TabContentHost.Visit;
        using var request = _refresh.Operations.TryBegin();
        if (request == null || (!browserConfirmed && !await ConfirmBrowserLoginAsync(provider.Label(), LoginPromptKey(target))) ||
            !request.Ready) return;

        BeginLoginWait(target);
        AccountResult? result;
        try { result = await connect(request); }
        finally { IsLoginWaiting = false; }
        if (_refresh.Stopping || result == null) return;
        if (result.Account is { } account)
        {
            _providerSnapshots.Invalidate(account);
            if (provider == AiProvider.Codex) UpdateCodexDisplayIndices();
            else UpdateDisplayIndices();
            NotifyStatsChanged();
#if WINDOWS_PROJECTS
            // Google login has committed and RunAsync released its reservation.
            // A declined or failed second login still gets the normal Google refresh.
            bool linked = offerAgy && result.ErrorKey == null && account is CloudAccount && visit == TabContentHost.Visit &&
                await TryConnectAgyAsync(account.id, AgyLinkIntent.AfterGoogle,
                    canContinue: () => ReferenceEquals(account, _directory.Find(provider, account.id)));
            if (_refresh.Stopping || !ReferenceEquals(account, _directory.Find(provider, account.id))) return;
            if (!linked) ShowLoginNotice(provider);
#else
            ShowLoginNotice(provider);
#endif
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

    internal Task RefreshWorkspaceAsync(RefreshTrace trace) => _refresh.RefreshAllAsync(RefreshPriority.Manual, trace: trace);

    private WorkspaceHomeView? ActiveWorkspace =>
        CurrentTab == "Workspace" && !IsLoginWaiting && (_refresh.Loaded || DocumentationPreview.Enabled) && !_refresh.Stopping
            ? TabContentHost.Content as WorkspaceHomeView : null;

    private async Task ShowAccountErrorAsync(object? account)
    {
        var key = account switch
        {
            CloudAccount cloud => cloud.LastErrorMessage,
            CodexAccount codex => codex.LastErrorMessage,
            _ => null
        };
        if (key is null) return;

        var provider = account is CloudAccount ? "Antigravity" : "Codex";
        var (title, description, reconnect) = RefreshFailure.Describe(key, provider);
        if (!reconnect)
        {
            await DisplayAlertAsync(title, description, LocalizationManager.Text("common.ok"));
            return;
        }

        using var promptReservation = _refresh.Operations.TryBegin();
        if (promptReservation == null) return;
        var prompt = LocalizationManager.Format(LoginPromptKey(account), provider);
        var confirmed = await DisplayAlertAsync(title, $"{description}\n\n{prompt}",
            LocalizationManager.Text("common.reauthenticate"), LocalizationManager.Text("common.close"));
        if (confirmed && promptReservation.Ready && account != null)
        {
            promptReservation.Dispose();
            await ReauthenticateAccountAsync(account);
        }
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
        using var request = _refresh.Operations.TryBegin();
        if (request == null) return;
        try
        {
            var providerTab = await SelectAccountFileProviderAsync();
            if (providerTab is null || !request.Ready) return;
            if (providerTab == AiProvider.Codex ? _codexAccountManager.LoadFailed : _accountManager.LoadFailed)
            {
                await DisplayAlertAsync(providerTab.Value.Label(), LocalizationManager.Text("account.recovery"),
                    LocalizationManager.Text("common.ok"));
                return;
            }
            if (!await DisplayAlertAsync(LocalizationManager.Text("common.export"),
                    LocalizationManager.Text("messages.export_privacy"), LocalizationManager.Text("common.export"),
                    LocalizationManager.Text("common.cancel")) || !request.Ready)
                return;

            var fileName = providerTab == AiProvider.Antigravity
                ? $"{AppBrand.FileStem}_accounts.json"
                : $"{AppBrand.FileStem}_codex_accounts.json";
            var json = _actions.Export(providerTab.Value);

            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
            var fileSaverResult = await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync(fileName, stream);
            
            if (!request.Ready) return;
            if (fileSaverResult.Exception is { } error) throw error;
            if (fileSaverResult.IsSuccessful)
            {
                await DisplayAlertAsync(
                    LocalizationManager.Text("messages.export_success_title"),
                    LocalizationManager.Text("messages.export_saved"),
                    LocalizationManager.Text("common.ok"));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!request.Ready) return;
            await DisplayAlertAsync(
                LocalizationManager.Text("errors.export_failed_title"),
                LocalizationManager.Text("errors.export_failed"),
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

    private List<AccountDigestEntry> BuildAccountDigestEntries() =>
        AccountDigest.Build(CodexAccounts, Accounts, DateTimeOffset.UtcNow);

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

    internal async Task OpenLinkAsync(string address)
    {
        int visit = TabContentHost.Visit;
        try
        {
            if (await Launcher.Default.OpenAsync(new Uri(address))) return;
        }
        catch (Exception ex) { Log.Error($"Browser launch failed ({ex.GetType().Name})"); }
        if (_refresh.Stopping || visit != TabContentHost.Visit || !IsLoaded) return;
#if WINDOWS
        await ShowWindowsNoticeAsync(AppBrand.Name, LocalizationManager.Text("errors.open_link"));
#else
        try { await DisplayAlertAsync(AppBrand.Name, LocalizationManager.Text("errors.open_link"), LocalizationManager.Text("common.ok")); }
        catch (Exception ex) { Log.Error($"Browser warning unavailable ({ex.GetType().Name})"); }
#endif
    }

    internal async void OnOpenCodexSiteClicked(object? sender, EventArgs e) =>
        await OpenLinkAsync("https://openai.com/codex/");

    internal async void OnOpenGitHubSourceClicked(object? sender, EventArgs e) =>
        await OpenLinkAsync("https://github.com/wenovaX/AiDeck");

    internal async void OnOpenGitHubReleasesClicked(object? sender, EventArgs e) =>
        await OpenLinkAsync("https://github.com/wenovaX/AiDeck/releases");

    internal async void OnSlackTestClicked(object? sender, EventArgs e)
    {
        await _notificationService.SendTestAsync();
    }

    internal async void OnOpenSlackApiClicked(object? sender, EventArgs e) =>
        await OpenLinkAsync("https://api.slack.com/apps");

    internal async void OnScheduledTestClicked(object? sender, EventArgs e)
    {
        await _notificationService.SendScheduledTestAsync();
    }
}
