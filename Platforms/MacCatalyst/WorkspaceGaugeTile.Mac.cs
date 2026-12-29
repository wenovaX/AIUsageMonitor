using AIUsageMonitor.Services;
using CoreAnimation;
using Microsoft.Maui.Platform;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    private CALayer? _selectionBackground;

    private void ClearSelectionBackground()
    {
        _selectionBackground?.RemoveFromSuperLayer();
        _selectionBackground?.Dispose();
        _selectionBackground = null;
    }

    private void UpdateSelectionBackground()
    {
        bool entering = _selectionBackground == null;
        ClearSelectionBackground();
        if (!_selected || !IsLoaded || Handler?.PlatformView is not UIKit.UIView view ||
            view.Bounds.Width <= 0 || _account == null) return;

        var identity = WorkspaceProviderIdentity.For(_account.Descriptor);
        var glass = SelectionGlass.For(identity);
        var backdrop = _selectionBackground = new CAGradientLayer
        {
            Frame = view.Bounds, CornerRadius = CardMetrics.CornerRadius, MasksToBounds = true,
            StartPoint = new(0, 0), EndPoint = new(.85, 1),
            BackgroundColor = glass.Underlay?.ToPlatform().CGColor,
            Colors = [glass.Start.ToPlatform().CGColor, glass.Middle.ToPlatform().CGColor, glass.End.ToPlatform().CGColor]
        };
        // Keep the center quiet for text. Each track casts its own light from the right.
        for (int i = 0; i < _frame.Meters.Length; i++)
        {
            var tint = _frame.Meters[i].Ink.ToPlatform();
            double y = SelectionGlass.TrackY(_frame.Meters.Length, i);
            using var glow = new CAGradientLayer
            {
                Frame = backdrop.Bounds, LayerType = CAGradientLayerType.Radial,
                StartPoint = new(.94, y), EndPoint = new(.45, y + .72),
                Colors = [tint.ColorWithAlpha(glass.TrackAlpha).CGColor, tint.ColorWithAlpha(0).CGColor]
            };
            backdrop.AddSublayer(glow);
        }
        view.Layer.InsertSublayer(backdrop, 0);
        if (!entering || UIKit.UIAccessibility.IsReduceMotionEnabled) return;
        using var fade = CABasicAnimation.FromKeyPath("opacity");
        fade.From = Foundation.NSNumber.FromFloat(.45f);
        fade.To = Foundation.NSNumber.FromFloat(1);
        fade.Duration = CardMotion.Selection;
        backdrop.AddAnimation(fade, "quota.selection");
    }
}
