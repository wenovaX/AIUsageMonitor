using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Services;
using CoreAnimation;
using UIKit;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private static bool AllowsNameScramble =>
        !UIAccessibility.IsReduceMotionEnabled && !UIAccessibility.IsVoiceOverRunning;

    private bool DetailMistReady => _detailMist.Handler?.PlatformView is UIView native &&
        native.Bounds.Width > 0 && native.Bounds.Height > 0;

    partial void PrepareDetailMist()
    {
        if (_detailMist.Handler?.PlatformView is UIView native)
            native.Layer.CornerRadius = CardMetrics.CornerRadius;
    }

    private void SetDetailContentVisibility(bool visible, bool animate)
    {
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        WorkspaceGaugeTile.SetRefreshVisibility(DetailContent, visible, animate);
        CATransaction.Commit();
    }

    private sealed class WorkspaceDetailPlatform(WorkspaceHomeView view) : IWorkspaceDetailPlatform
    {
        public WorkspaceDetailLayout Layout { get; } = new(510, 328, 15, 16, 14, 3, 148);

        public void ConfigureActions() => view.ConfigureMacWorkspace();

        public void UpdateActions(ProviderAccount? account, bool canLaunch)
        {
            view.OpenAgentTerminal.IsVisible = canLaunch;
            view.UpdateAntigravityActions(account);
        }

        public string TerminalHint(ProviderAccount account) =>
            account.Provider == AiProvider.Antigravity ? "workspace.agy_terminal_hint" : "workspace.codex_terminal_hint";

        public void RenderAntigravity(ProviderAccount account)
        {
            if (account.Quotas.Count == 0 && !account.AgyLinked)
                view.SetDetailContent(0, "workspace.agy_instruction");
            else
                view.RenderAntigravityDetails(account.Quotas);
        }

        public void ApplyTheme()
        {
            // UIKit can retain the previous button fill while this tab is detached.
            view.AccountMenuButton.BackgroundColor = AppPalette.Get("ActionBackground");
            view.AccountMenuButton.TextColor = AppPalette.Get("ActionText");
        }
    }
}
