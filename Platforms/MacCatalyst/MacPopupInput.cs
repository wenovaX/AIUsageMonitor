using AIUsageMonitor.Views;
using UIKit;
using Foundation;

namespace AIUsageMonitor;

public partial class MainPage
{
    private NSObject? _dismissObserver;
    private NSObject? _refreshShortcutObserver;
#if MAC_PERSONAL
    private NSObject? _terminalShortcutObserver;
#endif
    private UITapGestureRecognizer? _outsideClick;

    private void AttachMacPopupInput(object? sender, EventArgs args)
    {
        if (_outsideClick != null || Handler?.PlatformView is not UIView root) return;

        // Observe the initial hit, including controls and scroll views. Reject the
        // gesture so UIKit still delivers the click to its original target.
        _outsideClick = new UITapGestureRecognizer
        {
            CancelsTouchesInView = false,
            ButtonMaskRequired = UIEventButtonMask.Primary | UIEventButtonMask.Secondary,
            ShouldReceiveTouch = (_, touch) =>
            {
                _lastMacInput = Environment.TickCount64;
                DismissMacPopupsOutside(touch.View);
                return false;
            }
        };
        root.AddGestureRecognizer(_outsideClick);
        // Catalyst can keep the MAUI window active when another Mac app takes focus.
        _refreshShortcutObserver = NSNotificationCenter.DefaultCenter.AddObserver(
            new NSString("AIUsage.RefreshShortcut"), note =>
            {
                if (!_macShutdown.Started && !IsBusy && !AccountMenuOverlay.IsVisible && Navigation.ModalStack.Count == 0 &&
                    RefreshShortcutTarget is { AllowsRefreshShortcut: true } target)
                    _ = MacCallback.RunAsync(target.RefreshAllAsync);
            });
#if MAC_PERSONAL
        _terminalShortcutObserver = NSNotificationCenter.DefaultCenter.AddObserver(
            new NSString("AIUsage.TerminalShortcut"), note =>
            {
                if (!_macShutdown.Started && RefreshShortcutTarget is { } target)
                    _ = MacCallback.RunAsync(target.OpenSelectedTerminalAsync);
            });
#endif
        _dismissObserver = NSNotificationCenter.DefaultCenter.AddObserver(
            new NSString("AIUsage.DismissPopups"), _ => MacCallback.Invoke(() => DismissMacPopupsOutside(null)));
    }

    private void DetachMacPopupInput()
    {
        if (_outsideClick == null) return;
        if (_dismissObserver != null) NSNotificationCenter.DefaultCenter.RemoveObserver(_dismissObserver);
        _dismissObserver = null;
        if (_refreshShortcutObserver != null) NSNotificationCenter.DefaultCenter.RemoveObserver(_refreshShortcutObserver);
        _refreshShortcutObserver = null;
#if MAC_PERSONAL
        if (_terminalShortcutObserver != null) NSNotificationCenter.DefaultCenter.RemoveObserver(_terminalShortcutObserver);
        _terminalShortcutObserver = null;
#endif
        _outsideClick.View?.RemoveGestureRecognizer(_outsideClick);
        _outsideClick.Dispose();
        _outsideClick = null;
    }

    private void DismissMacPopupsOutside(UIView? source)
    {
        if (AccountMenuOverlay.IsVisible && !IsNativeDescendant(source, AccountMenuPopup) &&
            !IsNativeDescendant(source, _accountMenuButton))
            DismissAccountMenu(restoreFocus: false);
        if (TabContentHost.Content is WorkspaceHomeView workspace)
        {
            if (source == null) workspace.ClearMacHover();
            workspace.DismissPopupsOutside(source);
        }
    }

    internal static bool IsNativeDescendant(UIView? source, VisualElement? element) =>
        source != null && element?.Handler?.PlatformView is UIView view &&
        (source == view || source.IsDescendantOfView(view));
}
