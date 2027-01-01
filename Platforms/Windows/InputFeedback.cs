using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Media;

namespace AIUsageMonitor.Views;

internal static partial class InputFeedback
{
    private static async Task<bool> WaitForFrameAsync(VisualElement anchor, TaskCompletionSource frame)
    {
        if (anchor.Window?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window window ||
            !window.AppWindow.IsVisible ||
            window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
            return false;

        // Rendering runs before the draw. Cross one full frame, as on Mac Catalyst.
        int ticks = 0;
        void Rendering(object? sender, object args)
        {
            if (++ticks == 2) frame.TrySetResult();
        }
        CompositionTarget.Rendering += Rendering;
        try { return await FrameOrTimeoutAsync(frame.Task); }
        finally { CompositionTarget.Rendering -= Rendering; }
    }
}
