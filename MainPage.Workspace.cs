using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;

namespace AIUsageMonitor;

public partial class MainPage
{
    private readonly AccountDirectory _directory;
    private readonly ProviderSnapshots _providerSnapshots = new();
    private Button? _accountMenuButton;
    private bool _workspaceUpdatePending;

    private bool IsMenuOnly => _pagePlatform.IsMenuOnly;

    private bool CanRenderWorkspace => !IsMenuOnly && !_refresh.Stopping && CurrentTab == "Workspace";

    internal void OnAccountMenuClicked(object? sender, EventArgs e)
    {
        if (sender is Button button)
            OpenAccountMenu(button, add: false);
    }

    internal void OpenAccountMenu(Button button, bool add)
    {
        if (!CanRenderWorkspace) return;
        if (DismissAccountMenu())
            return;

        if (TabContentHost.Content is WorkspaceHomeView workspace)
        {
            workspace.DismissCardMenu(restoreFocus: false);
            workspace.DismissViewOptions(restoreFocus: false);
        }

        double bottom = button.Height;
        for (VisualElement? element = button; element != null && element != TabContentHost; element = element.Parent as VisualElement)
            bottom += element.Y;
        AccountMenuOverlay.Margin = new Thickness(0, bottom, 0, 0);
        AccountMenuPopup.Margin = new Thickness(0, 6, 24, 0);
        _accountMenuButton = button;
        AccountMenuOverlay.IsVisible = true;
        if (add)
        {
            ShowProviderChoices(fromRight: false);
            return;
        }
        AccountMenuActions.IsVisible = true;
        AddAccountChoices.IsVisible = false;
        AccountMenuPopup.Reveal();
        AddAccountMenuItem.Focus();
    }

    internal async Task<bool> SaveWorkspaceAliasAsync(ProviderAccount snapshot, string alias)
    {
        using var request = _refresh.Operations.TryBegin();
        if (request == null || !CanRenderWorkspace || IsAnonymousMode ||
            _directory.Find(snapshot.Provider, snapshot.Id) is not { } account) return false;

        // Keep removal, storage changes and shutdown behind the same write boundary.
        var save = request.RunAsync(async () =>
        {
            request.Check(snapshot.Provider, account);
            await _workspaceHomeViewModel.SaveAliasAsync(snapshot, alias);
            return new(account);
        }, "workspace.alias_save_failed");
        var result = await WithFeedbackAsync(save, "progress.updating");
        return ReferenceEquals(result?.Account, account);
    }

    // Use the normal queue and busy checks. A CLI recheck must never refresh unrelated providers.
    internal Task RefreshAntigravityAsync() =>
        _refresh.IsOffline ? Task.CompletedTask : _refresh.RefreshAllAsync(RefreshPriority.Manual, AiProvider.Antigravity,
            trace: RefreshTrace.Start(RefreshSource.Settings));

    internal Task ReauthenticateWorkspaceCodexAsync(string id)
    {
        if (DocumentationPreview.Enabled || ActiveWorkspace == null ||
            _directory.Find(AiProvider.Codex, id) is not CodexAccount account ||
            !ProviderAccountCatalog.CanReauthenticateCodex(account)) return Task.CompletedTask;
        if (_codexAccountManager.IsReadOnly)
            return ShowOperationErrorAsync(new(ErrorKey: "account.recovery"), AiProvider.Codex.Label());
        return LoginViaCodexCliAsync(account);
    }

    internal Task RefreshWorkspaceAccountAsync(AiProvider provider, string accountId, RefreshSource source)
    {
        if (ActiveWorkspace is not { } home ||
            _directory.Find(provider, accountId) is not { } account) return Task.CompletedTask;
        Func<Task>? showBusy = null;
#if WINDOWS_PROJECTS
        var visit = TabContentHost.Visit;
        showBusy = () =>
        {
            if (visit == TabContentHost.Visit && !IsMenuOnly)
                ShowLoginNotice(provider, "workspace.terminal_refresh_deferred");
            return Task.CompletedTask;
        };
#elif MAC_PERSONAL
        var visit = TabContentHost.Visit;
        showBusy = () => visit == TabContentHost.Visit && !IsMenuOnly
            ? ShowOperationErrorAsync(new(ErrorKey: TerminalBusyException.MessageKey), provider.Label())
            : Task.CompletedTask;
#endif
        return home.RefreshAccountAsync(provider, accountId, source, trace =>
            _refresh.RefreshAsync(provider, account, RefreshPriority.Manual,
                reuseServer: OperatingSystem.IsMacCatalyst(), showBusy: showBusy, trace: trace));
    }

    internal async Task CopyApiProjectKeyAsync(AiProvider provider, string accountId)
    {
        if (_directory.Find(provider, accountId) is not ApiProjectAccount account)
            return;

        try
        {
            // Legacy Google service-account JSON includes a private key. Never copy it.
            if (provider == AiProvider.GeminiApi && account.GeminiKeyFingerprint is null)
                throw new InvalidOperationException();
#if WINDOWS
            string credential = await ApiProjectUsageService.ReadKeyAsync(account);
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(credential);
            var options = new Windows.ApplicationModel.DataTransfer.ClipboardContentOptions
            {
                IsAllowedInHistory = false,
                IsRoamable = false
            };
            if (!Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(data, options))
                throw new InvalidOperationException();
            ShowLoginNotice(provider, "api_projects.copied");
#else
            throw new PlatformNotSupportedException();
#endif
        }
        catch (Exception ex)
        {
            Log.Error("Unable to copy API credential", ex);
            await DisplayAlertAsync(provider.Label(), LocalizationManager.Text("api_projects.copy_error"),
                LocalizationManager.Text("common.ok"));
        }
    }

    internal async Task DeleteWorkspaceAccountAsync(AiProvider provider, string accountId)
    {
        using var request = _refresh.Operations.TryBegin();
        if (request == null || _directory.Find(provider, accountId) is not { } account) return;
        var snapshot = ReadProviderAccounts().FirstOrDefault(a => a.Provider == provider && a.Id == accountId);
        if (snapshot == null) return;
        string label = snapshot.DisplayName;
        if (!IsAnonymousMode)
        {
            if (_workspaceHomeViewModel.ReadAlias(snapshot) is { } alias)
                label = alias;
            if (snapshot.ApiMetrics == null && !string.IsNullOrWhiteSpace(snapshot.Email) &&
                !string.Equals(snapshot.Email, label, StringComparison.OrdinalIgnoreCase))
                label += $"\n{snapshot.Email}";
        }
        var title = LocalizationManager.Text("account.remove.confirm_title");
        var message = LocalizationManager.Format("account.remove.confirm_message", snapshot.Descriptor.Label, label);
#if MAC_PERSONAL || WINDOWS_PROJECTS
        var profile = TerminalProtection.Profile.Capture(account);
        var visit = TabContentHost.Visit;
        var anonymous = IsAnonymousMode;
        if (profile != default)
        {
            var (busy, history) = await WithFeedbackAsync(Task.Run(() =>
            {
                try { return profile.IsBusy() ? (true, false) : (false, profile.HasHistory()); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
                { return (true, false); }
            }), "progress.accounts");
            if (!request.Ready || visit != TabContentHost.Visit || IsMenuOnly || anonymous != IsAnonymousMode ||
                !ReferenceEquals(_directory.Find(provider, accountId), account) ||
                profile != TerminalProtection.Profile.Capture(account)) return;
            if (busy)
            {
                await ShowOperationErrorAsync(new(ErrorKey: TerminalBusyException.MessageKey), title);
                return;
            }
            if (history) message += "\n\n" + LocalizationManager.Text("account.remove.cli_history");
        }
#endif
        if (!await DisplayAlertAsync(title, message,
            LocalizationManager.Text("common.remove_account"), LocalizationManager.Text("common.cancel"))) return;

        var result = await _actions.RemoveAsync(request, provider, account, _workspaceHomeViewModel.RemoveAliasAsync);
        if (_refresh.Stopping || result == null) return;
        if (provider == AiProvider.Antigravity) UpdateDisplayIndices();
        if (provider == AiProvider.Codex) UpdateCodexDisplayIndices();
        NotifyStatsChanged();
        await ShowOperationErrorAsync(result, result.ErrorKey == "api_projects.save_error" ? provider.Label() : title);
    }

    internal async Task ShowWorkspaceAccountNoticeAsync(ProviderAccount snapshot)
    {
        if (_directory.Find(snapshot.Provider, snapshot.Id) is not { } account)
            return;

        if (account.HasCredentialConflict)
            await DisplayAlertAsync(LocalizationManager.Text("workspace.login_conflict"),
                LocalizationManager.Text("workspace.login_conflict_detail"), LocalizationManager.Text("common.ok"));
        else if (account is ApiProjectAccount)
            await ShowApiProjectNoticeAsync(snapshot);
        else if (snapshot.HasError)
            await ShowAccountErrorAsync(account);
        else if (account is CodexAccount { PromoMessage: { } notice } && !string.IsNullOrWhiteSpace(notice))
        {
            await DisplayAlertAsync(LocalizationManager.Text("workspace.account_notice"),
                notice, LocalizationManager.Text("common.ok"));
        }
    }

    private void OnAccountMenuBackdropTapped(object? sender, TappedEventArgs e) => DismissAccountMenu();

    internal bool DismissAccountMenu(bool restoreFocus = true)
    {
        if (!AccountMenuOverlay.IsVisible || AccountMenuOverlay.InputTransparent)
            return false;

        _ = AccountMenuPopup.DismissAsync(AccountMenuOverlay);
        if (restoreFocus)
            _accountMenuButton?.Focus();
        _accountMenuButton = null;
        return true;
    }

    internal IReadOnlyList<ProviderAccount> ReadProviderAccounts() =>
        DocumentationPreview.Enabled ? DocumentationPreview.Accounts : _providerSnapshots.Read(_directory, IsAnonymousMode);

    private void OnWorkspaceNavigationClicked(object? sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: string tab })
            CurrentTab = tab;
    }

    private void UpdateWorkspaceNavigation()
    {
        var resources = Microsoft.Maui.Controls.Application.Current!.Resources;
        foreach (var button in PrimaryNavigation.Children.Concat(SecondaryNavigation.Children).OfType<Button>())
        {
            bool selected = Equals(button.CommandParameter, CurrentTab);
            button.BackgroundColor = selected ? (Color)resources["WorkspaceSelection"] : Colors.Transparent;
            button.TextColor = (Color)resources[selected ? "TextPrimary" : "TextSecondary"];
            button.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
        }
    }

    private bool _choicesCreated;

    private void CreateProviderChoices()
    {
        var styles = AddAccountChoices.Resources;
        foreach (var item in _directory.Registry.AddOptions)
        {
            if (item.Id == item.Group)
            {
                var heading = new Label { Text = item.Heading, Style = (Style)styles["AccountServiceHeading"] };
                heading.SetDynamicResource(Label.TextColorProperty, item.AccentKey);
                var band = new Border { Content = heading, Style = (Style)styles["AccountServiceBand"] };
                band.SetDynamicResource(BackgroundColorProperty, item.TagKey);
                AddAccountChoices.Children.Add(band);
            }
            var button = new WorkspaceMenuButton
            {
                Text = item.Connection == ProviderConnection.Antigravity && OperatingSystem.IsMacCatalyst()
                    ? LocalizationManager.Text("workspace.agy_link")
                    : item.AddTextKey is { } key ? LocalizationManager.Text(key) : item.Label,
                CommandParameter = item.Id,
                Style = (Style)styles["AccountServiceOption"]
            };
            button.Clicked += OnConnectAccountClicked;
            AddAccountChoices.Children.Add(button);
        }
        _choicesCreated = true;
    }

    private void OnAddAccountMenuClicked(object? sender, EventArgs e) => ShowProviderChoices(fromRight: true);

    private void ShowProviderChoices(bool fromRight)
    {
        if (!_choicesCreated) CreateProviderChoices();
        AccountMenuActions.IsVisible = false;
        AddAccountChoices.IsVisible = true;
        AccountMenuPopup.Reveal(fromRight: fromRight);
        BackFromAddAccount.Focus();
    }

    private void OnAddAccountBackClicked(object? sender, EventArgs e)
    {
        AddAccountChoices.IsVisible = false;
        AccountMenuActions.IsVisible = true;
        AccountMenuPopup.Reveal();
        AddAccountMenuItem.Focus();
    }

    private async void OnConnectAccountClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: AiProvider provider } || !_directory.Registry.Supports(provider) || !DismissAccountMenu())
            return;

        switch (_directory.Registry[provider].Connection)
        {
            case ProviderConnection.Antigravity:
#if MACCATALYST
                await ConnectAgyAsync();
#else
                await LoginWithGoogleAsync();
#endif
                break;
            case ProviderConnection.CodexCli:
                await LoginViaCodexCliAsync();
                break;
            case ProviderConnection.ApiProject:
                await ConnectApiProjectAsync(provider);
                break;
            case ProviderConnection.Observation:
                using (var request = _refresh.Operations.TryBegin())
                {
                    if (request == null) return;
                    var result = await request.AddObservedAsync(provider);
                    if (_refresh.Stopping || result == null) return;
                    RenderWorkspaceOverview();
                    await ShowOperationErrorAsync(result, _directory.Registry[provider].Label);
                }
                break;
        }
    }

    private void UpdateWorkspaceRefreshState(AiProvider provider, IRefreshableAccount account, bool canceled)
    {
        if (!CanRenderWorkspace || TabContentHost?.Content is not WorkspaceHomeView home)
            return;

        home.UpdateAccountRefreshState(provider, account.id,
            account.IsRefreshing, account.IsRefreshQueued, account.HasError, canceled);
    }

    private void UpdateWorkspaceOverview()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(UpdateWorkspaceOverview);
            return;
        }

        if (_workspaceUpdatePending || !CanRenderWorkspace ||
            (!_refresh.Loaded && !DocumentationPreview.Enabled))
            return;

        _workspaceUpdatePending = true;
        // Coalesce simultaneous quota commits, while refresh animation state is applied per card immediately.
        if (!Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), () =>
        {
            _workspaceUpdatePending = false;
            UiCallback.Run(UiOperation.Workspace, this, static page => page.RenderWorkspaceOverview());
        })) _workspaceUpdatePending = false;
    }

    private void RenderWorkspaceOverview()
    {
        if (CanRenderWorkspace &&
            TabContentHost?.Content is WorkspaceHomeView home)
        {
            home.SetOffline(_refresh.IsOffline);
            home.UpdateOverview(ReadProviderAccounts(), IsAnonymousMode);
        }
    }

}
