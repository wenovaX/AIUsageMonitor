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

    private bool CanRenderWorkspace =>
#if MACCATALYST
        !_menuOnly &&
#endif
        !_refresh.Stopping && CurrentTab == "Workspace";

    internal void OnAccountMenuClicked(object? sender, EventArgs e)
    {
        if (sender is not Button button)
            return;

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
        AccountMenuActions.IsVisible = true;
        AddAccountChoices.IsVisible = false;
        AccountMenuOverlay.IsVisible = true;
        AccountMenuPopup.Reveal();
        AddAccountMenuItem.Focus();
    }

    internal Task RefreshWorkspaceAccountAsync(AiProvider provider, string accountId) =>
        _directory.Find(provider, accountId) is { } account
            ? _refresh.RefreshAsync(provider, account, RefreshPriority.Manual, reuseServer: OperatingSystem.IsMacCatalyst())
            : Task.CompletedTask;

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
            string credential = await ApiProjectUsageService.UnprotectCredentialAsync(account.ProtectedCredential);
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(credential);
            var options = new Windows.ApplicationModel.DataTransfer.ClipboardContentOptions
            {
                IsAllowedInHistory = false,
                IsRoamable = false
            };
            if (!Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(data, options))
                throw new InvalidOperationException();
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
            if (snapshot.ApiMetrics != null)
                label = _workspaceHomeViewModel.ReadAlias(snapshot) ??
                    (provider == AiProvider.GeminiApi && snapshot.Email == null
                        ? $"{label} #{_actions.ProjectNumber(account)}" : label);
            else if (!string.IsNullOrWhiteSpace(snapshot.Email))
                label += $"\n{snapshot.Email}";
        }
        var title = LocalizationManager.Text("account.remove.confirm_title");
        if (!await DisplayAlertAsync(title,
            LocalizationManager.Format("account.remove.confirm_message", snapshot.Descriptor.Label, label),
            LocalizationManager.Text("common.yes"), LocalizationManager.Text("common.no"))) return;

        var result = await _actions.RemoveAsync(request, provider, account, _workspaceHomeViewModel.RemoveAlias);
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

        if (account is ApiProjectAccount)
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
                Text = item.AddTextKey is { } key ? LocalizationManager.Text(key) : item.Label,
                CommandParameter = item.Id,
                Style = (Style)styles["AccountServiceOption"]
            };
            button.Clicked += OnConnectAccountClicked;
            AddAccountChoices.Children.Add(button);
        }
        _choicesCreated = true;
    }

    private void OnAddAccountMenuClicked(object? sender, EventArgs e)
    {
        if (!_choicesCreated) CreateProviderChoices();
        AccountMenuActions.IsVisible = false;
        AddAccountChoices.IsVisible = true;
        AccountMenuPopup.Reveal(fromRight: true);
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
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), () =>
        {
            _workspaceUpdatePending = false;
            RenderWorkspaceOverview();
        });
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
