using System.Globalization;
using AIUsageMonitor.Localization;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Services;
using Microsoft.UI.Xaml.Automation.Peers;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private static bool AllowsNameScramble =>
        CardMotion.Enabled && !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged);

    private bool DetailMistReady => _detailMist.Width > 0 && _detailMist.Height > 0;

    partial void ApplyDetailMotionPreference()
    {
        // The refresh phase is already idle while the checkmark or fade is settling.
        if (!CardMotion.Enabled) _detailPaint?.ReduceMotion();
    }

    private void SetDetailContentVisibility(bool visible, bool animate) =>
        WorkspaceGaugeTile.SetRefreshVisibility(DetailContent, visible, animate);

    private sealed class WorkspaceDetailPlatform(WorkspaceHomeView view) : IWorkspaceDetailPlatform
    {
        public WorkspaceDetailLayout Layout { get; } = new(620, 280, 12, 13, 11, 2, 126);

        public void ConfigureActions()
        {
#if WINDOWS_PROJECTS
            view.ConfigureAgyActions();
#endif
        }

        public void UpdateActions(ProviderAccount? account, bool canLaunch)
        {
#if WINDOWS_PROJECTS
            view.UpdateWindowsTerminalActions(account, canLaunch);
#endif
        }

#if WINDOWS_PROJECTS
        public void UpdateMenu(ProviderAccount account) => view.UpdateAgyMenu(account);
#endif
        public string TerminalHint(ProviderAccount account) => account.Provider switch
        {
            AiProvider.GeminiApi => "launch_options.gemini_hint",
            AiProvider.OpenAiApi => "launch_options.openai_hint",
            AiProvider.Antigravity => account.AgyLinked ? "workspace.agy_terminal_windows" : "workspace.agy_link_windows",
            _ => "workspace.codex_terminal_windows"
        };

        public void UpdateApiDetails(ProviderAccount account)
        {
            if (account.Provider != AiProvider.GeminiApi || account.LastUpdated is not { } checkedAt) return;
            var local = checkedAt.ToLocalTime();
            var culture = CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage);
            var stamp = view._detailMetrics[1];
            stamp.Value.Text = local.ToString("t", culture);
            stamp.Value.TextColor = AppPalette.Get("TextStrong");
            stamp.ResetTime.Text = local.ToString("D", culture);
            stamp.ResetTime.TextColor = AppPalette.Get("TextSecondary");
            stamp.ResetTime.IsVisible = true;
        }

        public void RenderAntigravity(ProviderAccount account) => view.RenderAntigravityDetails(account.Quotas);
    }
}
