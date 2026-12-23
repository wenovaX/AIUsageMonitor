using AIUsageMonitor.Services;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Microsoft.Maui.Platform;
using UIKit;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    private readonly record struct RefillMark(int Step, float Strength, float? Pulse, bool Breathe);
    private CALayer? _refillMarks;
    private (int Count, RefillMark First, RefillMark Second, CGRect Bounds, Color Ink, bool Motion) _refillState;

    internal void ClearRefillMarks()
    {
        _refillMarks?.RemoveFromSuperLayer();
        _refillMarks?.Dispose();
        _refillMarks = null;
    }

    private void UpdateRefillMarks(DateTimeOffset now)
    {
        if (_error || _account?.RequiresSubscription != false || !_gauge.IsLoaded ||
            _gauge.Handler?.PlatformView is not UIView view || view.Bounds.Width <= 0)
        {
            ClearRefillMarks();
            return;
        }

        // Quantize separately so a long window can brighten even when its tip barely moves.
        RefillMark Mark(int index)
        {
            if (index >= _frame.Meters.Length) return default;
            var quota = _quotas[index];
            // Round up so even the final minute of a monthly window retains its dot.
            int step = (int)MathF.Ceiling(ProviderQuotaSummary.RemainingRefillFraction(quota, now) * 1000);
            var pulse = ProviderQuotaSummary.RefillPulseProgress(quota, now);
            return new(step, ProviderQuotaSummary.RefillStrength(quota), pulse is float value ? MathF.Round(value, 2) : null,
                quota.WindowDurationSeconds is QuotaWindows.FiveHourWindow or QuotaWindows.WeeklyWindow);
        }

        var first = Mark(0);
        var second = Mark(1);
        if (first.Step == 0 && second.Step == 0)
        {
            ClearRefillMarks();
            return;
        }

        var bounds = view.Bounds;
        var ink = AppPalette.Get("GaugeRefill");
        bool motion = !UIAccessibility.IsReduceMotionEnabled;
        var state = (_frame.Meters.Length, first, second, bounds, ink, motion);
        if (_refillMarks != null && state == _refillState) return;
        ClearRefillMarks();
        _refillState = state;
        var marks = _refillMarks = new CALayer { Frame = bounds };
        var color = ink.ToPlatform().CGColor;
        Span<PointF> points = stackalloc PointF[WorkspaceGaugeDrawable.MaxPoints];
        for (int index = 0; index < _frame.Meters.Length; index++)
        {
            var (step, strength, progress, breathe) = index == 0 ? first : second;
            if (step == 0) continue;
            int count = WorkspaceGaugeDrawable.Trace(points, (float)bounds.Width, (float)bounds.Height,
                _frame.Meters.Length - 1 - index, step / 1000f);
            if (count == 0) continue;
            using var path = new CGPath();
            CGPoint tip = new(points[0].X, points[0].Y), previous = tip;
            path.MoveToPoint(tip);
            for (int j = 1; j < count; j++)
            {
                var next = new CGPoint(points[j].X, points[j].Y);
                if (next != tip) previous = tip;
                tip = next;
                path.AddLineToPoint(tip);
            }
            float intensity = progress ?? 0;
            bool soon = progress.HasValue;
            using var line = new CAShapeLayer
            {
                Frame = bounds, Path = path, FillColor = null, StrokeColor = color,
                LineCap = CAShapeLayer.CapRound, LineWidth = 1f + strength * (.8f + .45f * intensity), LineDashPattern = [3, 5],
                Opacity = strength * (.82f + .18f * intensity)
            };
            marks.AddSublayer(line);
            bool animate = motion && _quotas[index].Used >= _quotas[index].Limit * .5;
            if (animate)
            {
                // One full dash + gap per loop keeps the measured path and tip fixed.
                using var drift = CABasicAnimation.FromKeyPath("lineDashPhase");
                drift.From = NSNumber.FromFloat(0);
                drift.To = NSNumber.FromFloat(8);
                drift.Duration = (soon ? CardMotion.FastDrift : CardMotion.Drift) + 1.6 * (1 - strength);
                drift.RepeatCount = float.PositiveInfinity;
                drift.TimingFunction = CAMediaTimingFunction.FromName(CAMediaTimingFunction.Linear);
                line.AddAnimation(drift, "quota.refill.flow");
            }
            bool accent = breathe && soon && animate;
            double duration = accent
                ? CardMotion.RefillBreath + (CardMotion.RefillBreathNear - CardMotion.RefillBreath) * intensity
                : CardMotion.RefillPulse;
            using var dot = Spotlight(tip, previous, intensity, accent, duration);
            float scale = .55f + .45f * strength;
            var transform = dot.AffineTransform;
            transform.Scale(scale, scale);
            dot.AffineTransform = transform;
            float brightness = .12f + .88f * strength;
            dot.Opacity = brightness;
            marks.AddSublayer(dot);
            if (!soon || !animate) continue;
            float peak = accent ? 1f : .94f + .06f * intensity;
            float trough = accent ? .48f + .1f * intensity : .52f + .2f * intensity;
            Pulse(dot, "opacity", brightness * peak, brightness * trough, duration);
        }
        view.Layer.InsertSublayer(marks, 0);
    }

    private static void Pulse(CALayer layer, string property, float from, float to, double duration)
    {
        using var animation = CABasicAnimation.FromKeyPath(property);
        animation.From = NSNumber.FromFloat(from);
        animation.To = NSNumber.FromFloat(to);
        animation.Duration = duration;
        animation.AutoReverses = true;
        animation.RepeatCount = float.PositiveInfinity;
        animation.TimingFunction = CAMediaTimingFunction.FromName(CAMediaTimingFunction.EaseInEaseOut);
        layer.AddAnimation(animation, "quota.refill." + property);
    }

    private static CALayer Spotlight(CGPoint tip, CGPoint previous, float intensity, bool accent, double duration)
    {
        // Local -X points back along the track toward the percentage. Keep that
        // point short so the final minutes never obscure the number.
        var angle = (float)Math.Atan2(tip.Y - previous.Y, tip.X - previous.X);
        var light = new CALayer
        {
            Position = tip, Bounds = new CGRect(-16, -16, 32, 32),
            AffineTransform = CGAffineTransform.MakeRotation(angle)
        };
        bool dark = !AppPalette.IsLight;
        var glow = AppPalette.Get("GaugeRefillGlow").ToPlatform();
        using var halo = new CAGradientLayer
        {
            Frame = light.Bounds, LayerType = CAGradientLayerType.Radial,
            StartPoint = new(.5, .5), EndPoint = new(1, 1),
            Colors = [glow.CGColor, glow.ColorWithAlpha(accent ? .68f : .48f).CGColor, glow.ColorWithAlpha(0).CGColor],
            Locations = [0, .32f, 1], Opacity = (dark ? 1f : .65f) * (.45f + .45f * intensity)
        };
        if (accent)
        {
            // Pulse the halo independently so the star stays anchored to the measured tip.
            float peak = (dark ? 1f : .84f) * (.85f + .15f * intensity);
            Pulse(halo, "opacity", peak, peak * .42f, duration);
            Pulse(halo, "transform.scale", CardMotion.HaloMaxScale, CardMotion.HaloMinScale, duration);
        }
        light.AddSublayer(halo);

        float size = 5.5f + 2.5f * intensity;
        float waist = size * .31f;
        float tail = size * 1.65f;
        using var path = new CGPath();
        float nose = size * .68f;
        path.MoveToPoint(-nose, 0);
        path.AddQuadCurveToPoint(-waist, -waist, 0, -size);
        path.AddQuadCurveToPoint(waist, -waist, tail, 0);
        path.AddQuadCurveToPoint(waist, waist, 0, size);
        path.AddQuadCurveToPoint(-waist, waist, -nose, 0);
        path.CloseSubpath();
        using var star = new CAShapeLayer
        {
            Path = path, FillColor = AppPalette.Get("GaugeRefillStar").ToPlatform().CGColor,
            ShadowColor = glow.CGColor, ShadowRadius = 2, ShadowOpacity = 1, ShadowOffset = CGSize.Empty
        };
        light.AddSublayer(star);
        return light;
    }
}
