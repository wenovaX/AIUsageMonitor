using AIUsageMonitor.Services;

namespace AIUsageMonitor.PlatformAbstractions;

// One instance per drawer. Shared code owns selection, cancellation and focus.
// Effects which do not exist on a target need no controls or event subscriptions.
internal interface IWorkspaceDetailPlatform
{
    WorkspaceDetailLayout Layout { get; }
    void ConfigureActions();
    void UpdateActions(ProviderAccount? account, bool canLaunch);
    void UpdateMenu(ProviderAccount account) { }
    string TerminalHint(ProviderAccount account);
    void UpdateApiDetails(ProviderAccount account) { }
    void RenderAntigravity(ProviderAccount account);
    void ApplyTheme() { }
}

internal sealed record WorkspaceDetailLayout(
    double CompactWidth, double CompactHeight, double CaptionSize, double TimeSize, double DateSize,
    double RowSpacing, double CompactQuotaHeight);
