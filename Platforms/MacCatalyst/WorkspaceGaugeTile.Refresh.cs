using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using Microsoft.Maui.Platform;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    // UIFontWeight resolves native symbols. Share these fixed-size fonts across cards.
    private static class RefreshFonts
    {
        internal static readonly UIFont Queued = UIFont.SystemFontOfSize(15, UIFontWeight.Semibold)!;
        internal static readonly UIFont Running = UIFont.SystemFontOfSize(16, UIFontWeight.Semibold)!;
        internal static readonly UIFont Check = UIFont.SystemFontOfSize(26, UIFontWeight.Bold)!;
    }

    private const string Fill = "quota.fill";
    private const string Spread = "quota.spread";
    private CALayer? _wash;
    private CALayer? _queuedMask;
    private CALayer? _flow;
    private bool _mistPaused;
    private CALayer? _queueDots;
    private UILabel? _refreshLabel;
    private CALayer? _lights;
    private string? _refreshMessage;
    private bool _cardInfoHidden;

    internal void PauseMist(bool paused)
    {
        if (_mistPaused == paused) return;
        _mistPaused = paused;
        if (paused) StopRefreshMotion();
        else ResumeRefreshMotion();
    }

    private void StopMistFlow()
    {
        _wash?.RemoveAnimation("quota.refill.opacity");
        _flow?.RemoveFromSuperLayer();
        _flow?.Dispose();
        _flow = null;
    }

    private void StartMistFlow(CALayer host, CGRect bounds, Color outer, Color inner)
    {
        var flow = _flow = new CALayer { Frame = bounds };
        host.InsertSublayerAbove(flow, _wash!);
        for (int i = 0; i < 2; ++i)
        {
            using var mask = new CALayer { Frame = bounds, Contents = MistMask(i) };
            using var wisp = new CALayer
            {
                Frame = bounds, Mask = mask, Opacity = 0,
                BackgroundColor = (i == 0 ? outer : inner).ToPlatform().CGColor
            };
            flow.AddSublayer(wisp);
            double cycle = RefreshMist.Cycle(i);
            float peak = RefreshMist.Peak(i);
            float sign = i == 0 ? 1 : -1;
            float x = sign * RefreshMist.TravelX * (float)bounds.Width;
            float y = sign * RefreshMist.TravelY * (float)bounds.Height;
            Repeat(wisp, "transform.translation.x", cycle, 0, (0, x), (cycle, -x));
            Repeat(wisp, "transform.translation.y", cycle, 0, (0, y), (cycle, -y));
            Repeat(wisp, "opacity", cycle, 0, (0, 0), (cycle * (i == 0 ? .22 : .43), peak),
                (.70 * cycle, peak * .68f), (cycle, 0));
        }
    }

    private void ConfigureRefreshMotion()
    {
        _mistView.Loaded += (_, _) => ResumeRefreshMotion();
        _mistView.SizeChanged += (_, _) => ResumeRefreshMotion();
        _mistView.Unloaded += (_, _) => StopRefreshMotion();
    }

    private void ClearPaint()
    {
        StopMistFlow();
        ClearLights();
        _wash?.RemoveFromSuperLayer();
        _wash?.Dispose();
        _wash = null;
        _queuedMask = null;
        ClearQueueDots();
        _refreshLabel?.RemoveFromSuperview();
        _refreshLabel?.Dispose();
        _refreshLabel = null;
    }

    internal void StopRefreshMotion()
    {
        ClearPaint();
        ShowCardInfo(true);
        this.AbortAnimation(Fill);
        if (_frame.Previous == null) return;
        _frame.Previous = null;
        _gauge.Invalidate();
    }

    private void ShowMacRefresh(bool completed, bool failed, int version)
    {
        _refreshMessage = _refreshPhase switch
        {
            RefreshPhase.Queued => "workspace.card_queued",
            RefreshPhase.Running => "workspace.refreshing",
            _ when completed => failed ? "workspace.refresh_failed" : "workspace.refresh_complete",
            _ => null
        };
        UpdateDescription(phaseOnly: true);
        if (!completed)
        {
            if (_refreshPhase == RefreshPhase.Idle) StopRefreshMotion();
            else ResumeRefreshMotion();
            return;
        }

        StopMistFlow();
        // A fast CLI response can arrive mid-spread. Hold that frame through the checkmark.
        if (_wash?.Sublayers is { } pigments)
        {
            CATransaction.Begin();
            CATransaction.DisableActions = true;
            foreach (var pigment in pigments)
            {
                if (pigment.Mask is not { } mask || mask.PresentationLayer is not { } current) continue;
                mask.ContentsRect = current.ContentsRect;
                mask.RemoveAnimation(Spread);
            }
            CATransaction.Commit();
        }
        ClearLights();
        if (_refreshLabel is { } label)
        {
            label.Text = failed ? LocalizationManager.Text("workspace.refresh_failed") : "✓";
            label.TextColor = AppPalette.Get(failed ? "Danger" : "Success").ToPlatform();
            if (!failed)
            {
                label.Font = RefreshFonts.Check;
                if (!UIAccessibility.IsReduceMotionEnabled)
                {
                    using var pop = CABasicAnimation.FromKeyPath("transform.scale");
                    pop.From = NSNumber.FromFloat(.56f);
                    pop.To = NSNumber.FromFloat(1);
                    pop.Duration = CardMotion.Check;
                    pop.TimingFunction = CAMediaTimingFunction.FromControlPoints(.2f, 1.65f, .4f, 1);
                    label.Layer.AddAnimation(pop, "quota.check");
                }
            }
        }
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(failed ? CardMotion.FailedMs : CardMotion.CompletedMs), () =>
        {
            if (version != _refreshFeedbackVersion) return;
            ShowCardInfo(true, animate: true);
            if (_refreshLabel != null) FadeOut(_refreshLabel.Layer, CardMotion.LabelFade);
            if (_wash != null) FadeOut(_wash, CardMotion.Reveal);
            Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(CardMotion.Reveal + .01), () =>
            {
                if (version != _refreshFeedbackVersion) return;
                ClearPaint();
                _refreshMessage = null;
                UpdateDescription();
            });
        });
    }

    private static void FadeOut(CALayer layer, double seconds)
    {
        float from = layer.Opacity;
        layer.Opacity = 0;
        if (UIAccessibility.IsReduceMotionEnabled) return;
        using var fade = CABasicAnimation.FromKeyPath("opacity");
        fade.From = NSNumber.FromFloat(from);
        fade.To = NSNumber.FromFloat(0);
        fade.Duration = seconds;
        layer.AddAnimation(fade, "quota.fade");
    }

    private void ShowCardInfo(bool visible, bool animate = false)
    {
        // These text views are input-transparent. Changing UIView.Alpha makes UIKit
        // walk the focus hierarchy for every row of every queued card.
        _cardInfoHidden = !visible;
        void Set(VisualElement element)
        {
            if (element.Handler?.PlatformView is not UIView view) return;
            var layer = view.Layer;
            bool hidden = layer.Opacity == 0;
            if (hidden && !visible) return;
            layer.RemoveAnimation("quota.reveal");
            layer.Opacity = visible ? 1 : 0;
            if (!animate || !visible || !hidden || UIAccessibility.IsReduceMotionEnabled) return;
            using var fade = CABasicAnimation.FromKeyPath("opacity");
            fade.From = NSNumber.FromFloat(0);
            fade.To = NSNumber.FromFloat(1);
            fade.Duration = CardMotion.Reveal;
            fade.TimingFunction = CAMediaTimingFunction.FromName(CAMediaTimingFunction.EaseInEaseOut);
            layer.AddAnimation(fade, "quota.reveal");
        }
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        Set(_name);
        Set(_statusText);
        foreach (var row in _quotaRows) Set(row);
        if (_resetAction != null)
        {
            _resetAction.IsVisible = visible && _dueRows != 0;
            Set(_resetAction);
        }
        CATransaction.Commit();
    }

    internal void ResumeRefreshMotion()
    {
        if (_mistPaused || _refreshPhase == RefreshPhase.Idle || !_mistView.IsLoaded ||
            _mistView.Handler?.PlatformView is not UIView view || view.Bounds.Width <= 0) return;
        var bounds = view.Bounds;
        bool running = _refreshPhase == RefreshPhase.Running;
        // Promote the existing queued wash in place, including its label.
        if (!running || _queuedMask == null || _wash?.Frame != bounds)
            ClearPaint();

        ShowCardInfo(false);
        if (_refreshLabel == null)
        {
            _refreshLabel = new UILabel(new CGRect(bounds.Width / 2 - 80, bounds.Height / 2 - 18, 160, 36))
            {
                TextAlignment = UITextAlignment.Center,
                UserInteractionEnabled = false, AdjustsFontSizeToFitWidth = true
            };
            view.AddSubview(_refreshLabel);
        }
        _refreshLabel.Text = LocalizationManager.Text(running ? "workspace.card_refreshing" : "workspace.card_queued");
        _refreshLabel.Font = running ? RefreshFonts.Running : RefreshFonts.Queued;
        _refreshLabel.TextColor = AppPalette.Get(running ? "TextPrimary" : "TextSecondary").ToPlatform();

        var meters = _frame.Meters;
        if (_wash == null)
        {
            _wash = new CALayer { Frame = bounds, Opacity = .22f };
            view.Layer.InsertSublayer(_wash, 0);
        }
        var wash = _wash;
        // Every track starts with its own pigment. Composite before applying
        // overall opacity so overlapping washes don't double the brightness.
        CALayer AddPigment(Color color, float opacity)
        {
            var mask = new CALayer { Frame = bounds };
            using var pigment = new CALayer
            {
                Frame = bounds, BackgroundColor = color.ToPlatform().CGColor,
                Opacity = opacity, Mask = mask
            };
            wash.AddSublayer(pigment);
            return mask;
        }
        if (!running)
        {
            if (!UIAccessibility.IsReduceMotionEnabled)
                Repeat(wash, "opacity", RefreshMist.Wait, 0, (0, .14f), (RefreshMist.Wait / 2, .30f), (RefreshMist.Wait, .14f));
            _queuedMask = AddPigment(AppPalette.Get("TextMuted"), .72f);
            InkMask.Outer.Apply(_queuedMask, animate: false);
            AddQueueDots(_refreshLabel);
            return;
        }
        StopMistFlow();
        ClearQueueDots();
        var neutral = _queuedMask;
        _queuedMask = null;
        var outer = AddPigment(meters.Length > 0 ? meters[^1].Ink : AppPalette.Get("Accent"), 1);
        var inner = meters.Length == 2 ? AddPigment(meters[0].Ink, .82f) : null;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        if (neutral != null) InkMask.Outer.Apply(neutral, neutral: true);
        InkMask.Outer.Apply(outer);
        if (inner != null) InkMask.Inner.Apply(inner);
        CATransaction.Commit();
        if (UIAccessibility.IsReduceMotionEnabled) return;
        StartMistFlow(view.Layer, bounds, meters.Length > 0 ? meters[^1].Ink : AppPalette.Get("Accent"),
            meters.Length == 2 ? meters[0].Ink : AppPalette.Get("Accent"));
        AddLights();
    }

    private void AddQueueDots(UILabel label)
    {
        if (UIAccessibility.IsReduceMotionEnabled) return;

        var dots = _queueDots = new CALayer { Frame = label.Bounds };
        label.Layer.AddSublayer(dots);
        var color = AppPalette.Get("Accent").ToPlatform();
        for (int i = 0; i < 3; i++)
        {
            using var dot = new CALayer
            {
                Frame = new CGRect(label.Bounds.Width / 2 - 2 + (i - 1) * 10, label.Bounds.Height - 5, 4, 4),
                BackgroundColor = color.CGColor, CornerRadius = 2, Opacity = .24f
            };
            dots.AddSublayer(dot);
            using var pulse = CABasicAnimation.FromKeyPath("opacity");
            pulse.From = NSNumber.FromFloat(.24f);
            pulse.To = NSNumber.FromFloat(.95f);
            pulse.Duration = CardMotion.QueuePulse;
            pulse.TimeOffset = (2 - i) * .23;
            pulse.AutoReverses = true;
            pulse.RepeatCount = float.PositiveInfinity;
            pulse.TimingFunction = CAMediaTimingFunction.FromName(CAMediaTimingFunction.EaseInEaseOut);
            dot.AddAnimation(pulse, "quota.wait");
        }
    }

    private void ClearQueueDots()
    {
        _queueDots?.RemoveFromSuperLayer();
        _queueDots?.Dispose();
        _queueDots = null;
    }

    private void ClearLights()
    {
        _lights?.RemoveFromSuperLayer();
        _lights?.Dispose();
        _lights = null;
    }

    private void AddLights()
    {
        if (_frame.Meters.Length == 0 || !_gauge.IsVisible || _gauge.Handler?.PlatformView is not UIView gauge)
            return;
        var bounds = gauge.Bounds;
        var lights = _lights = new CALayer { Frame = bounds };
        gauge.Layer.AddSublayer(lights);
        Span<PointF> points = stackalloc PointF[WorkspaceGaugeDrawable.MaxPoints];
        var lightColor = AppPalette.Get("GaugeRefreshLight").ToPlatform().CGColor;
        for (int i = 0; i < _frame.Meters.Length; i++)
        {
            int count = WorkspaceGaugeDrawable.Trace(points, (float)bounds.Width, (float)bounds.Height, i, 1);
            if (count == 0) continue;
            using var path = new CGPath();
            path.MoveToPoint(points[0].X, points[0].Y);
            for (int j = 1; j < count; j++) path.AddLineToPoint(points[j].X, points[j].Y);
            using var trace = new CAShapeLayer
            {
                Frame = bounds, Path = path, FillColor = null, LineWidth = 2.5f,
                LineCap = CAShapeLayer.CapRound, StrokeColor = lightColor,
                Opacity = .72f, ShadowColor = lightColor, ShadowRadius = 2.5f,
                ShadowOffset = CGSize.Empty, ShadowOpacity = .5f
            };
            lights.AddSublayer(trace);
            Sweep("strokeStart", -.065f);
            Sweep("strokeEnd", 0);
            void Sweep(string key, float offset)
            {
                using var sweep = CABasicAnimation.FromKeyPath(key);
                // Follow the shrinking edge toward the percentage.
                sweep.From = NSNumber.FromFloat(1.065f + offset);
                sweep.To = NSNumber.FromFloat(offset);
                sweep.Duration = CardMotion.Sweep;
                sweep.RepeatCount = float.PositiveInfinity;
                trace.AddAnimation(sweep, key);
            }
        }
    }
}
