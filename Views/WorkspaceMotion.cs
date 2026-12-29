using AIUsageMonitor.PlatformAbstractions;

namespace AIUsageMonitor.Views;

// The same travel, timing and opacity on Core Animation and WinUI. Neither
// engine needs an image of the previous account, or a layout pass per frame.
internal static class WorkspaceMotion
{
    private static readonly IWorkspaceMotion Native =
#if MACCATALYST
        new MacWorkspaceMotion();
#else
        new WindowsWorkspaceMotion();
#endif

    internal static void OpenDrawer(VisualElement panel) =>
        Native.Reveal(panel, CardMotion.DrawerOpen, 0, 12, .62f);

    internal static void SwitchAccount(VisualElement body, int direction) =>
        Native.Reveal(body, CardMotion.DrawerSwitch, 5 * direction, 0, .72f);

    internal static Task CloseDrawerAsync(VisualElement panel) => Native.HideAsync(panel, 7);

    internal static void OpenPopup(VisualElement popup, bool fromRight) =>
        Native.Reveal(popup, CardMotion.Popup, fromRight ? 6 : 0, fromRight ? 0 : -5, .55f);

    internal static Task ClosePopupAsync(VisualElement popup) => Native.HideAsync(popup, -3);
}
