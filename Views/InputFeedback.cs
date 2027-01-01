namespace AIUsageMonitor.Views;

internal static partial class InputFeedback
{
    // Call on the UI thread after reserving the action and showing its feedback.
    internal static async Task<bool> AfterFrameAsync(VisualElement anchor)
    {
        if (!anchor.IsLoaded || !anchor.IsVisible || anchor.Handler?.PlatformView == null) return false;
#if WINDOWS || MACCATALYST
        try
        {
            // Keep the action out of the native frame callback.
            var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return await WaitForFrameAsync(anchor, frame);
        }
        catch (Exception ex) when (ex is NotSupportedException or NotImplementedException or
            ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            // A disappearing window or unavailable frame source must not drop the action.
        }
#endif
        await Task.Yield();
        return false;
    }

    // A cold or software-rendered window can take several hundred ms to paint.
    // Normal input resumes at the frame. The deadline is only for a stalled/hidden window.
    private static async Task<bool> FrameOrTimeoutAsync(Task frame)
    {
        try { await frame.WaitAsync(TimeSpan.FromSeconds(1)); }
        catch (TimeoutException) { return frame.IsCompletedSuccessfully; }
        return true;
    }
}
