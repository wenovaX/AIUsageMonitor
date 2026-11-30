using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;

namespace AIUsageMonitor;

public partial class MainPage
{
    private Button? _accountMenuButton;
    private bool _workspaceUpdatePending;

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

        _accountMenuButton = button;
        AccountMenuOverlay.IsVisible = true;
        AccountMenuPopup.Reveal();
        AddAccountMenuItem.Focus();
    }

    private IRefreshableAccount? FindWorkspaceAccount(AiProvider provider, string accountId) => provider switch
    {
        AiProvider.Antigravity => Accounts.FirstOrDefault(item => item.id == accountId),
        AiProvider.Codex => CodexAccounts.FirstOrDefault(item => item.id == accountId),
        AiProvider.Cursor => CursorAccounts.FirstOrDefault(item => item.id == accountId),
        _ => null
    };

    internal Task RefreshWorkspaceAccountAsync(AiProvider provider, string accountId) =>
        FindWorkspaceAccount(provider, accountId) is { } account
            ? RefreshStoredAccountAsync(provider, account, RefreshPriority.Manual)
            : Task.CompletedTask;

    internal Task DeleteWorkspaceAccountAsync(AiProvider provider, string accountId) => provider switch
    {
        AiProvider.Codex => ConfirmRemoveCodexAccountAsync(accountId),
        AiProvider.Cursor => ConfirmRemoveCursorAccountAsync(accountId),
        AiProvider.Antigravity => RemoveAccountWithConfirmationAsync(
            accountId,
            Accounts,
            account => account.id,
            account => account.DisplayName,
            account => account.DisplayEmail,
            AiProvider.Antigravity,
            _accountManager.RemoveAccountAsync,
            UpdateDisplayIndices),
        _ => Task.CompletedTask
    };

    internal async Task ShowWorkspaceAccountNoticeAsync(ProviderAccount snapshot)
    {
        if (FindWorkspaceAccount(snapshot.Provider, snapshot.Id) is not { } account)
            return;

        if (snapshot.HasError)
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
        if (!AccountMenuOverlay.IsVisible)
            return false;

        AccountMenuPopup.CancelAnimations();
        AccountMenuOverlay.IsVisible = false;
        if (restoreFocus)
            _accountMenuButton?.Focus();
        _accountMenuButton = null;
        return true;
    }

    private IReadOnlyList<ProviderAccount> ReadProviderAccounts() =>
        DocumentationPreview.Enabled ? DocumentationPreview.Accounts
            : ProviderAccountCatalog.Read(Accounts, CodexAccounts, CursorAccounts, IsAnonymousMode);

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

    private async Task AddAccountFromWorkspaceAsync()
    {
        var provider = await DisplayActionSheetAsync(
            LocalizationManager.Text("workspace.add_provider"),
            LocalizationManager.Text("common.cancel"), null, "Antigravity", "Codex", "Cursor");

        switch (provider)
        {
            case "Antigravity":
                await LoginWithGoogleAsync();
                break;
            case "Codex":
                await LoginViaCodexCliAsync();
                break;
            case "Cursor":
                await PromptAddCursorAccount();
                break;
        }
    }

    private void UpdateWorkspaceRefreshState(AiProvider provider, IRefreshableAccount account, bool canceled)
    {
        if (_isShuttingDown || TabContentHost?.Content is not WorkspaceHomeView home)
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

        if (_workspaceUpdatePending || _isShuttingDown || CurrentTab != "Workspace" ||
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
        if (!_isShuttingDown && CurrentTab == "Workspace" &&
            TabContentHost?.Content is WorkspaceHomeView home)
        {
            home.UpdateOverview(ReadProviderAccounts(), IsAnonymousMode);
        }
    }

}
