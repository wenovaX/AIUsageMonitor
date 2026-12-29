using AIUsageMonitor.Views;

namespace AIUsageMonitor.PlatformAbstractions;

// Owned by one cached workspace. Visible rows and recycling stay in the shared view.
internal interface IWorkspaceViewport
{
    bool IsHidden { get; }
    double ContentHeight { get; }
    void Attach();
    void Show();
    void Hide();
    void SetWindowHidden(bool hidden);
    void ConfigureTile(WorkspaceGaugeTile tile);
    void UpdateTile(WorkspaceGaugeTile tile, bool entering, bool inView, bool grouped);
    void SetDetailInset(double inset);
    Task ScrollToAsync(double offset);
}
