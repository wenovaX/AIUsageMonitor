using AIUsageMonitor.Views;

namespace AIUsageMonitor.PlatformAbstractions;

// One adapter per MainPage. Some shell hooks exist only on one desktop.
internal interface IMainPagePlatform
{
    bool UsesMenuBar => false;
    bool IsMenuOnly => false;
    void PrepareLayout() { }
    void ObserveLoad();
    void ConnectWindow(bool interactive) { }
    void OnSettingsChanged(string? propertyName) { }
    void OnRefreshStarted() { }
    void OnWorkspaceReady() { }
    void SetWindowHidden(bool hidden) { }
    void SetOffline(WorkspaceHomeView? workspace, bool offline);

    // Stop Mac observers before the final save. Windows input stays attached until it finishes.
    void BeforeShutdown() { }
    void AfterShutdown() { }
}
