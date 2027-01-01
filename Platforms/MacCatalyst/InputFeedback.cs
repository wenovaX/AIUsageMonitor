using CoreAnimation;
using Foundation;
using UIKit;

namespace AIUsageMonitor.Views;

internal static partial class InputFeedback
{
    private static async Task<bool> WaitForFrameAsync(VisualElement anchor, TaskCompletionSource frame)
    {
        if (anchor.Handler?.PlatformView is not UIView { Hidden: false, Window: { Hidden: false } window } ||
            window.WindowScene?.ActivationState != UISceneActivationState.ForegroundActive)
            return false;

        // Display links fire before drawing. Let one full display interval pass.
        int ticks = 0;
        using var link = CADisplayLink.Create(() =>
        {
            if (++ticks == 2) frame.TrySetResult();
        });
        try
        {
            link.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
            return await FrameOrTimeoutAsync(frame.Task);
        }
        finally { link.Invalidate(); }
    }
}
