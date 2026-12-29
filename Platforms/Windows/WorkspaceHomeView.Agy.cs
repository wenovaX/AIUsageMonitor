#if WINDOWS_PROJECTS
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private void ConfigureAgyActions()
    {
        // Reuse the launch slot during repair so the drawer actions never shift.
        AgyConnect.WidthRequest = OpenAgentTerminal.WidthRequest = 116;
        AgyConnect.Margin = OpenAgentTerminal.Margin;
        AgyConnect.Text = LocalizationManager.Text("workspace.agy_relink");
        ToolTipProperties.SetText(AgyConnect, AgyConnect.Text);
        AgyConnect.SetDynamicResource(Button.TextColorProperty, "Warning");
        AgyConnect.Clicked += async (_, _) =>
        {
            if (DocumentationPreview.Enabled || !AgyConnect.IsVisible ||
                SelectedTerminal is not { Provider: AiProvider.Antigravity } key ||
                SelectedAccount()?.AgyNeedsRelink != true || BindingContext is not MainPage page) return;
            await page.ConnectAgyAsync(key.Id);
        };
        CardMenuAgy.Clicked += async (_, _) =>
        {
            // The right-clicked card may differ from the selected drawer account.
            if (DocumentationPreview.Enabled || !CardMenuAgy.IsVisible ||
                _cardMenuAccount is not { Provider: AiProvider.Antigravity } key ||
                BindingContext is not MainPage page) return;
            DismissCardMenu(restoreFocus: false);
            await page.ConnectAgyAsync(key.Id);
        };
    }

    private void UpdateWindowsTerminalActions(ProviderAccount? account, bool canLaunch)
    {
        bool repair = canLaunch && account is { Provider: AiProvider.Antigravity, AgyNeedsRelink: true };
        OpenAgentTerminal.IsVisible = canLaunch && !repair;
        AgyConnect.IsVisible = repair;
    }

    private void UpdateAgyMenu(ProviderAccount account)
    {
        bool agy = account.Provider == AiProvider.Antigravity && CardMenuTerminal.IsVisible;
        CardMenuAgy.IsVisible = agy;
        if (agy)
            CardMenuAgy.Text = LocalizationManager.Text(account.AgyLinked || account.AgyNeedsRelink
                ? "workspace.agy_relink" : "workspace.agy_link");
        CardMenuTerminal.IsEnabled = !agy || !account.AgyNeedsRelink;
    }
}
#endif
