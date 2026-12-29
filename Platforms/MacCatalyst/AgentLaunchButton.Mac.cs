#if MACCATALYST && MAC_PERSONAL
using AIUsageMonitor.Services;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Microsoft.Maui.Platform;
using UIKit;

namespace AIUsageMonitor.Views;

public sealed partial class AgentLaunchButton
{
    private CAGradientLayer? _surface, _shine;
    private bool _pendingPaint;

    public AgentLaunchButton()
    {
        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += (_, _) => Glint();
        GestureRecognizers.Add(pointer);
        Pressed += (_, _) => SetPressed(true);
        Released += (_, _) => SetPressed(false);
        HandlerChanging += (_, _) => ClearLayers();
        SizeChanged += (_, _) => QueuePaint();
        Loaded += (_, _) => QueuePaint();
        Unloaded += (_, _) => ClearLayers();
    }

    internal partial void Present(AiProvider provider, bool reveal)
    {
        var tint = AppPalette.Get(provider == AiProvider.Codex ? "CodexLaunchStart" : "AgyLaunchStart");
        bool changed = _provider != provider || !ReferenceEquals(_tint, tint);
        _provider = provider;
        _tint = tint;
        TextColor = AppPalette.Get("AgentLaunchText");
        if (changed || _surface == null || _paintedTitle != Text) QueuePaint();
        else if (reveal) Glint();
    }

    private void ClearLayers()
    {
        _surface?.RemoveFromSuperLayer();
        _surface?.Dispose();
        _shine?.Dispose();
        _surface = _shine = null;
    }

    // SizeChanged precedes UIKit's frame update. Coalesce title, layout and
    // visibility changes, then use the arranged MAUI dimensions for the layer.
    private void QueuePaint()
    {
        if (_pendingPaint) return;
        _pendingPaint = true;
        Dispatcher.Dispatch(Paint);
    }

    private void Paint()
    {
        _pendingPaint = false;
        if (_provider == null || !IsLoaded || Handler?.PlatformView is not UIView view ||
            Width <= 0 || Height <= 0) return;

        ClearLayers();
        bool codex = _provider == AiProvider.Codex;
        var prefix = codex ? "CodexLaunch" : "AgyLaunch";
        var ink = AppPalette.Get("AgentLaunchText");
        var spark = AppPalette.Get(prefix + "Spark");
        CGColor Tint(Color color, float alpha = 1) => color.WithAlpha(alpha).ToPlatform().CGColor;
        var bounds = new CGRect(0, 0, Width, Height);
        // The asymmetric content padding reserves 21 pt (mark and gap).
        // Center the pair using the actual title width, also in a stretched menu.
        var reserved = Padding.Left - Padding.Right;
        // UIKit can retain the previous intrinsic title width across provider
        // switches. Measure the new string, without waiting for another layout.
        _paintedTitle = Text;
        using var title = new NSString(Text ?? "");
        var attributes = new UIStringAttributes
        {
            Font = (view as UIButton)?.TitleLabel?.Font ?? UIFont.BoldSystemFontOfSize((float)FontSize)
        };
        double labelWidth = title.GetSizeUsingAttributes(attributes).Width;
        var markLeft = Math.Max(8, Math.Round((Width - labelWidth - reserved) * .5) - 2);
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        try
        {
            _surface = new CAGradientLayer
            {
                Frame = bounds, CornerRadius = CornerRadius, MasksToBounds = true,
                BorderWidth = .85f, BorderColor = Tint(spark, .52f),
                StartPoint = new(0, .1), EndPoint = new(1, .85),
                Colors = [Tint(_tint!), Tint(AppPalette.Get(prefix + "End"))]
            };
            view.Layer.InsertSublayer(_surface, 0);
            using var gloss = new CAGradientLayer
            {
                Frame = bounds, StartPoint = new(.5, 0), EndPoint = new(.5, .65),
                Colors = [Tint(ink, .18f), Tint(ink, 0)]
            };
            _surface.AddSublayer(gloss);
            using var halo = new CAGradientLayer
            {
                Frame = new(markLeft - 20, Height / 2 - 29, 58, 58),
                LayerType = CAGradientLayerType.Radial, StartPoint = new(.5, .5), EndPoint = new(1, 1),
                Colors = [Tint(spark, .36f), Tint(spark, 0)]
            };
            _surface.AddSublayer(halo);

            using var mark = new CGPath();
            if (codex)
            {
                mark.MoveToPoint(2, 4);
                mark.AddLineToPoint(7, 9);
                mark.AddLineToPoint(2, 14);
                mark.MoveToPoint(9, 14);
                mark.AddLineToPoint(16, 14);
            }
            else
            {
                Star(mark, 7, 10, 7);
                Star(mark, 14, 4, 3.3f);
            }
            using var symbol = new CAShapeLayer
            {
                Frame = new(markLeft, Height / 2 - 9, 18, 18), Path = mark,
                FillColor = codex ? null : Tint(spark), StrokeColor = codex ? Tint(spark) : null,
                LineWidth = 2.1f, LineJoin = CAShapeLayer.JoinRound, LineCap = CAShapeLayer.CapRound,
                ShadowColor = Tint(spark), ShadowOffset = CGSize.Empty, ShadowRadius = 3, ShadowOpacity = .65f
            };
            _surface.AddSublayer(symbol);
            _shine = new CAGradientLayer
            {
                Frame = new(-60, 0, 56, bounds.Height),
                StartPoint = new(.12, .24), EndPoint = new(.88, .76),
                Colors = [Tint(ink, 0), Tint(ink, .2f), Tint(ink, 0)]
            };
            _surface.AddSublayer(_shine);
        }
        finally { CATransaction.Commit(); }
        Glint();
    }

    private static void Star(CGPath path, float x, float y, float r)
    {
        path.MoveToPoint(x, y - r);
        path.AddQuadCurveToPoint(x + r * .16f, y - r * .16f, x + r, y);
        path.AddQuadCurveToPoint(x + r * .16f, y + r * .16f, x, y + r);
        path.AddQuadCurveToPoint(x - r * .16f, y + r * .16f, x - r, y);
        path.AddQuadCurveToPoint(x - r * .16f, y - r * .16f, x, y - r);
        path.CloseSubpath();
    }

    private void SetPressed(bool pressed)
    {
        if (_surface == null) return;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _surface.Opacity = pressed ? .73f : 1;
        CATransaction.Commit();
    }

    private void Glint()
    {
        if (_shine == null || _surface == null || UIAccessibility.IsReduceMotionEnabled) return;
        using var sweep = CABasicAnimation.FromKeyPath("transform.translation.x");
        using var start = NSNumber.FromInt32(0);
        using var end = NSNumber.FromDouble(_surface.Bounds.Width + 64);
        sweep.From = start;
        sweep.To = end;
        sweep.Duration = GlintDuration;
        _shine.AddAnimation(sweep, "agent.glint");
    }
}
#endif
