using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;

namespace AIUsageMonitor;

public partial class MainPage
{
    private readonly ProviderSnapshots _providerSnapshots = new();
    private Button? _accountMenuButton;
    private bool _workspaceUpdatePending;

    private bool CanRenderWorkspace =>
#if MACCATALYST
        !_menuOnly &&
#endif
        !_isShuttingDown && CurrentTab == "Workspace";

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

    private IRefreshableAccount? FindWorkspaceAccount(AiProvider provider, string accountId) => provider switch
    {
        AiProvider.Antigravity => Accounts.FirstOrDefault(item => item.id == accountId),
        AiProvider.Codex => CodexAccounts.FirstOrDefault(item => item.id == accountId),
        AiProvider.OpenAiApi or AiProvider.GeminiApi => _apiProjects.Accounts.FirstOrDefault(
            item => item.Provider == provider && item.id == accountId),
        _ => null
    };

    internal Task RefreshWorkspaceAccountAsync(AiProvider provider, string accountId) =>
        FindWorkspaceAccount(provider, accountId) is { } account
            ? RefreshStoredAccountAsync(provider, account, RefreshPriority.Manual, reuseServer: OperatingSystem.IsMacCatalyst())
            : Task.CompletedTask;

    internal async Task CopyApiProjectKeyAsync(AiProvider provider, string accountId)
    {
        var account = _apiProjects.Accounts.FirstOrDefault(item => item.Provider == provider && item.id == accountId);
        if (account is null)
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

    internal Task DeleteWorkspaceAccountAsync(AiProvider provider, string accountId) => provider switch
    {
        AiProvider.Codex => ConfirmRemoveCodexAccountAsync(accountId),
        AiProvider.OpenAiApi or AiProvider.GeminiApi => RemoveApiProjectAsync(provider, accountId),
        AiProvider.Antigravity => RemoveAccountWithConfirmationAsync(
            accountId,
            Accounts,
            account => account.id,
            account => account.DisplayName,
            account => account.DisplayEmail,
            AiProvider.Antigravity,
            id => RemoveLocalAccountAsync(new(AiProvider.Antigravity, id),
                () => _accountManager.RemoveAccountEntryAsync(id)),
            UpdateDisplayIndices),
        _ => Task.CompletedTask
    };

    internal async Task ShowWorkspaceAccountNoticeAsync(ProviderAccount snapshot)
    {
        if (FindWorkspaceAccount(snapshot.Provider, snapshot.Id) is not { } account)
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

    private IReadOnlyList<ProviderAccount> ReadProviderAccounts() =>
        DocumentationPreview.Enabled ? DocumentationPreview.Accounts : ReadStoredProviders();

    private IReadOnlyList<ProviderAccount> ReadStoredProviders()
    {
#if MACCATALYST
        return _providerSnapshots.Read(Accounts, CodexAccounts, IsAnonymousMode);
#else
        return _providerSnapshots.Read(Accounts, CodexAccounts, IsAnonymousMode, _apiProjects.Accounts);
#endif
    }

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

    private void OnAddAccountMenuClicked(object? sender, EventArgs e)
    {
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
        if (sender is not Button { CommandParameter: AiProvider provider } || !ProviderAvailability.Supports(provider) || !DismissAccountMenu())
            return;

        switch (provider)
        {
            case AiProvider.Antigravity:
#if MACCATALYST
                await ConnectAgyAsync();
#else
                await LoginWithGoogleAsync();
#endif
                break;
            case AiProvider.Codex:
                await LoginViaCodexCliAsync();
                break;
            case AiProvider.OpenAiApi or AiProvider.GeminiApi:
                await ConnectApiProjectAsync(provider);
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
            (!_accountsLoaded && !DocumentationPreview.Enabled))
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
            home.SetOffline(_refreshCoordinator.IsOffline);
            home.UpdateOverview(ReadProviderAccounts(), IsAnonymousMode);
        }
    }

}
