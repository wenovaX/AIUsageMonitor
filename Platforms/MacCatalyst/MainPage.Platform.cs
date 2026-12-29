using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Views;
using Foundation;

namespace AIUsageMonitor;

public partial class MainPage
{
    private sealed class MainPagePlatform(MainPage page) : IMainPagePlatform
    {
        public bool UsesMenuBar => true;
        public bool IsMenuOnly => page._menuOnly;

        public void ObserveLoad() => page.Loaded += page.AttachMacPopupInput;
        public void OnRefreshStarted() => page.InstallMenuBar();
        public void OnWorkspaceReady() => page.PrepareIdleTabs();

        public void OnSettingsChanged(string? propertyName)
        {
            if (propertyName == nameof(page.NotificationSettings.HideDockOnClose))
                page.ApplyDockPreference();
        }

        public void SetOffline(WorkspaceHomeView? workspace, bool offline)
        {
            workspace?.SetOffline(offline);
            NSNotificationCenter.DefaultCenter.PostNotificationName(new NSString("AIUsage.NetworkChanged"), null);
        }

        public void BeforeShutdown()
        {
            page.Loaded -= page.AttachMacPopupInput;
            MacCallback.Invoke(page.DetachMacPopupInput);
            MacCallback.Invoke(page.RemoveMenuObservers);
        }
    }
}
