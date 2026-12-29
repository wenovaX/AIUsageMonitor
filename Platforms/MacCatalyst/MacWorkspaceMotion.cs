using AIUsageMonitor.PlatformAbstractions;
using CoreAnimation;
using Foundation;
using UIKit;

namespace AIUsageMonitor.Views;

// Use presentation-layer animations so layout, hit testing and selection are final immediately.
internal sealed class MacWorkspaceMotion : IWorkspaceMotion
{
    private const string Fade = "workspace.fade";
    private const string Move = "workspace.move";

    public void Reveal(VisualElement element, double seconds, int x, int y, float opacity)
    {
        if (element.Handler?.PlatformView is not UIView view) return;
        var layer = view.Layer;
        layer.RemoveAnimation(Fade);
        layer.RemoveAnimation(Move);
        layer.Opacity = 1;
        if (UIAccessibility.IsReduceMotionEnabled) return;
        Animate(layer, Fade, "opacity", opacity, 1, seconds);
        Animate(layer, Move, x != 0 ? "transform.translation.x" : "transform.translation.y", x != 0 ? x : y, 0, seconds);
    }

    public Task HideAsync(VisualElement element, int y)
    {
        if (element.Handler?.PlatformView is not UIView view || UIAccessibility.IsReduceMotionEnabled)
            return Task.CompletedTask;
        var layer = view.Layer;
        var opacity = layer.PresentationLayer?.Opacity ?? layer.Opacity;
        // The model stays invisible until the overlay is dismissed or revealed again.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        CATransaction.CompletionBlock = () => completion.TrySetResult();
        layer.Opacity = 0;
        Animate(layer, Fade, "opacity", opacity, 0, CardMotion.Hide);
        Animate(layer, Move, "transform.translation.y", 0, y, CardMotion.Hide);
        CATransaction.Commit();
        return completion.Task;
    }

    private static void Animate(CALayer layer, string key, string property, float from, float to, double seconds)
    {
        using var animation = CABasicAnimation.FromKeyPath(property);
        using var start = NSNumber.FromFloat(from);
        using var end = NSNumber.FromFloat(to);
        animation.From = start;
        animation.To = end;
        animation.Duration = seconds;
        animation.TimingFunction = CAMediaTimingFunction.FromName(CAMediaTimingFunction.EaseOut);
        layer.AddAnimation(animation, key);
    }
}
