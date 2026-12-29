using AIUsageMonitor.Services;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Microsoft.Maui.Platform;
using UIKit;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    private readonly RefillRow?[] _refillRows = new RefillRow?[CardMetrics.Rows];
    private CALayer? _refillMarks;
    private (int Count, RefillMark First, RefillMark Second, CGRect Bounds, Color Ink, bool Motion) _refillState;

    private sealed class RefillRow(double phase) : IDisposable
    {
        internal readonly CALayer Root = new();
        internal readonly CAShapeLayer Trail = new()
        {
            FillColor = null, LineCap = CAShapeLayer.CapRound, LineDashPattern = [3, 5]
        };
        internal CAShapeLayer? Digits;
        internal (string Label, RefillCue Cue, bool Glow, bool Motion, float Clearance) Style;
        internal double DriftDuration;
        private double _started, _cycle;

        internal double Phase(double cycle)
        {
            double time = CAAnimation.CurrentMediaTime();
            if (_cycle > 0) phase = (phase + (time - _started) / _cycle) % 1;
            _started = time;
            _cycle = cycle;
            return phase;
        }

        public void Dispose()
        {
            Root.RemoveFromSuperLayer();
            Digits?.Dispose();
            Trail.Dispose();
            Root.Dispose();
        }
    }

    internal void ClearRefillMarks()
    {
        for (int i = 0; i < _refillRows.Length; i++)
        {
            _refillRows[i]?.Dispose();
            _refillRows[i] = null;
        }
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
            var mark = RefillMark.For(_quotas[index], now);
            if (!mark.Visible) return default;
            return mark with
            {
                // Round up so even the final minute of a monthly window retains its readout.
                Fraction = MathF.Ceiling(mark.Fraction * 1000) / 1000f,
                Pulse = mark.Pulse is float value ? MathF.Round(value, 2) : null,
                Cue = mark.Cue.KeyframeCue
            };
        }

        var first = Mark(0);
        var second = Mark(1);
        if (!first.Visible && !second.Visible)
        {
            ClearRefillMarks();
            return;
        }

        var bounds = view.Bounds;
        var ink = AppPalette.Get("GaugeRefill");
        bool motion = !UIAccessibility.IsReduceMotionEnabled;
        var state = (_frame.Meters.Length, first, second, bounds, ink, motion);
        if (_refillMarks != null && state == _refillState) return;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        try
        {
            if (_refillMarks == null)
            {
                _refillMarks = new CALayer();
                view.Layer.InsertSublayer(_refillMarks, 0);
            }
            _refillMarks.Frame = bounds;
            PointF? inner = UpdateRow(0, first, null);
            UpdateRow(1, second, inner);
            _refillState = state;
        }
        finally { CATransaction.Commit(); }

        PointF? UpdateRow(int index, RefillMark mark, PointF? inner)
        {
            int track = _frame.Meters.Length - 1 - index;
            Span<PointF> points = stackalloc PointF[WorkspaceGaugeDrawable.MaxPoints];
            int count = !mark.Visible ? 0 :
                WorkspaceGaugeDrawable.Trace(points, (float)bounds.Width, (float)bounds.Height, track, mark.Fraction);
            var row = _refillRows[index];
            if (count == 0)
            {
                row?.Dispose();
                _refillRows[index] = null;
                return null;
            }

            var previous = index == 0 ? _refillState.First : _refillState.Second;
            bool geometryChanged = row == null || previous.Fraction != mark.Fraction ||
                bounds != _refillState.Bounds || _refillState.Count != _frame.Meters.Length;
            if (row == null)
            {
                row = _refillRows[index] = new RefillRow(_frame.GlowPhases[index]);
                row.Root.AddSublayer(row.Trail);
                if (index == 0) _refillMarks!.InsertSublayer(row.Root, 0);
                else _refillMarks!.AddSublayer(row.Root);
            }
            var line = row.Trail;
            line.Hidden = !mark.HasGlow;
            if (geometryChanged)
            {
                row.Root.Frame = line.Frame = bounds;
                using var path = new CGPath();
                path.MoveToPoint(points[0].X, points[0].Y);
                for (int j = 1; j < count; j++) path.AddLineToPoint(points[j].X, points[j].Y);
                line.Path = path;
            }
            float intensity = mark.Pulse ?? 0;
            line.StrokeColor = ink.ToPlatform().CGColor;
            line.LineWidth = 1f + mark.Strength * (.8f + .45f * intensity);
            line.Opacity = mark.Strength * (.82f + .18f * intensity);
            double duration = motion && mark.Moving && mark.HasGlow ?
                (mark.Pulse.HasValue ? CardMotion.FastDrift : CardMotion.Drift) + 1.6 * (1 - mark.Strength) : 0;
            if (row.DriftDuration != duration)
            {
                row.DriftDuration = duration;
                if (duration == 0) line.RemoveAnimation("quota.refill.flow");
                else
                {
                    using var drift = CABasicAnimation.FromKeyPath("lineDashPhase");
                    drift.From = NSNumber.FromFloat(0);
                    drift.To = NSNumber.FromFloat(8);
                    drift.Duration = duration;
                    drift.RepeatCount = float.PositiveInfinity;
                    drift.TimingFunction = CAMediaTimingFunction.FromName(CAMediaTimingFunction.Linear);
                    line.AddAnimation(drift, "quota.refill.flow");
                }
            }

            var center = RefillDisplay.Center(points[count - 1], mark.Label!.Length, (float)bounds.Width, track, inner);
            // Beyond the maximum bloom radius, clearance no longer changes the artwork.
            bool animate = motion && mark.HasGlow;
            float clearance = mark.HasGlow ? Math.Min(48f, RefillDisplay.TextClearance(center)) : 0;
            var style = (mark.Label, mark.Cue, mark.HasGlow, animate, clearance);
            if (row.Digits == null || row.Style != style)
            {
                row.Digits?.RemoveFromSuperLayer();
                row.Digits?.Dispose();
                row.Style = style;
                row.Digits = Countdown(row.Root, center, mark, animate ? mark.Cue.Cycle : null,
                    row.Phase(animate ? mark.Cue.Cycle : 0));
            }
            else row.Digits.Position = new CGPoint(center.X, center.Y);
            return center;
        }
    }

    // Core Animation holds the final value for the rest of each cycle.
    private static void Repeat(CALayer layer, string property, double cycle, double phase,
        params (double Time, float Value)[] frames)
    {
        using var animation = CAKeyFrameAnimation.FromKeyPath(property);
        animation.KeyTimes = frames.Select(f => NSNumber.FromDouble(f.Time / cycle)).ToArray();
        animation.Values = frames.Select(f => NSNumber.FromFloat(f.Value)).ToArray();
        animation.Duration = cycle;
        animation.TimeOffset = cycle * phase;
        animation.RepeatCount = float.PositiveInfinity;
        layer.AddAnimation(animation, "quota.refill." + property);
    }

    private static void Comet(CALayer backdrop, float half, double cycle, double phase, RefillCue cue)
    {
        using var orbit = new CGPath();
        var point = RefillDisplay.Orbit(half, 0);
        orbit.MoveToPoint(point.X, point.Y);
        for (int i = 1; i <= 48; i++)
        {
            point = RefillDisplay.Orbit(half, i / 48f);
            orbit.AddLineToPoint(point.X, point.Y);
        }
        var glow = AppPalette.Get(cue.GlowRole).ToPlatform().CGColor;
        var ink = AppPalette.Get(cue.DigitRole).ToPlatform().CGColor;
        void Segment(double delay, float width, CGColor color)
        {
            using var line = new CAShapeLayer
            {
                Bounds = backdrop.Bounds, Position = CGPoint.Empty, Path = orbit, FillColor = null,
                AffineTransform = CGAffineTransform.MakeScale(cue.OrbitScale, cue.OrbitScale),
                StrokeColor = color, LineWidth = width, LineCap = CAShapeLayer.CapRound, StrokeEnd = 0,
                ShadowColor = glow, ShadowOffset = CGSize.Empty, ShadowRadius = 2, ShadowOpacity = 1
            };
            backdrop.AddSublayer(line);
            const double start = CardMotion.LapStart, finish = start + CardMotion.LapDuration;
            Repeat(line, "strokeEnd", cycle, phase, (0, 0), (start, 0), (finish, 1), (cycle, 1));
            Repeat(line, "strokeStart", cycle, phase, (0, 0), (start + delay, 0), (finish + delay, 1), (cycle, 1));
            Repeat(line, "opacity", cycle, phase, (0, 0), (start, 0), (start + .05, 1), (finish, 1), (finish + delay, 0), (cycle, 0));
        }
        Segment(cue.TailDelay, cue.TailWidth, glow);
        Segment(.023, 2 * cue.HeadRadius, ink);
    }

    private static CAShapeLayer Countdown(CALayer marks, PointF center, RefillMark mark, double? cycle, double phase)
    {
        var label = mark.Label!;
        var cue = mark.Cue;
        const float scale = RefillDisplay.Scale;
        float half = RefillDisplay.HalfWidth(label.Length);
        var ink = AppPalette.Get(cue.DigitRole).ToPlatform();
        using var digits = RefillDisplay.Create(label);
        var backdrop = new CAShapeLayer
        {
            Position = new CGPoint(center.X, center.Y),
            Bounds = new CGRect(-half, -5.6f, half * 2, 11.2f),
            AffineTransform = CGAffineTransform.MakeScale(scale, scale),
            Path = digits, FillColor = null, LineWidth = 4.6f,
            LineCap = CAShapeLayer.CapRound, LineJoin = CAShapeLayer.JoinRound,
            StrokeColor = AppPalette.Get("Canvas").ToPlatform().CGColor
        };
        marks.AddSublayer(backdrop);
        using var face = new CAShapeLayer
        {
            Bounds = backdrop.Bounds, Position = CGPoint.Empty,
            Path = digits, FillColor = null, LineWidth = RefillDisplay.CoreWidth,
            LineCap = CAShapeLayer.CapRound, LineJoin = CAShapeLayer.JoinRound,
            StrokeColor = ink.CGColor
        };
        if (!mark.HasGlow)
        {
            backdrop.AddSublayer(face);
            return backdrop;
        }

        var glow = AppPalette.Get(cue.GlowRole).ToPlatform();
        float light = cue.Light;
        float bloom = RefillDisplay.Bloom(light, AppPalette.IsLight);
        float rx = .8f * half + 12 + 6 * light;
        float ry = 11 + 5 * light;
        float clearance = RefillDisplay.TextClearance(center);
        float shift = Math.Max(0, rx - 1.36f * clearance / cue.PeakScale) * .5f;
        using var aura = new CAGradientLayer
        {
            Frame = new CGRect(2 * shift - rx, -ry, (rx - shift) * 2, ry * 2),
            LayerType = CAGradientLayerType.Radial, StartPoint = new(.5, .5), EndPoint = new(1, 1),
            Colors = [glow.CGColor, glow.ColorWithAlpha(.38f).CGColor, glow.ColorWithAlpha(0).CGColor],
            Locations = [0, .48f, 1], Opacity = .48f * bloom
        };
        backdrop.AddSublayer(aura);
        using var halo = new CAShapeLayer
        {
            Bounds = backdrop.Bounds, Position = CGPoint.Empty,
            Path = digits, FillColor = null, LineWidth = 2.1f,
            LineCap = CAShapeLayer.CapRound, LineJoin = CAShapeLayer.JoinRound,
            StrokeColor = glow.CGColor, Opacity = .55f * bloom,
            ShadowColor = glow.CGColor, ShadowOpacity = 1, ShadowRadius = 3 + light, ShadowOffset = CGSize.Empty
        };
        backdrop.AddSublayer(halo);
        using var edge = new CAShapeLayer
        {
            Bounds = backdrop.Bounds, Position = CGPoint.Empty,
            Path = digits, FillColor = null, LineWidth = 2.02f,
            LineCap = CAShapeLayer.CapRound, LineJoin = CAShapeLayer.JoinRound,
            StrokeColor = backdrop.StrokeColor, Opacity = .45f
        };
        backdrop.AddSublayer(edge);
        face.ShadowColor = glow.CGColor;
        face.ShadowRadius = 1.4f;
        face.ShadowOpacity = bloom;
        face.ShadowOffset = CGSize.Empty;
        backdrop.AddSublayer(face);
        if (cycle is double duration)
        {
            void Flash(CALayer layer, string property, float idle, float peak) =>
                Repeat(layer, property, duration, phase, (0, idle), (CardMotion.FlashPeak, peak),
                    (CardMotion.FlashFade, idle + (peak - idle) * .3f), (CardMotion.BurstEnd, idle), (duration, idle));
            using var flare = new CALayer
            {
                Bounds = new CGRect(0, 0, Math.Min(clearance, cue.FlareWidth) * 2, 1), Position = CGPoint.Empty,
                BackgroundColor = ink.CGColor, CornerRadius = .5f, Opacity = 0,
                ShadowColor = glow.CGColor, ShadowRadius = 2, ShadowOpacity = 1, ShadowOffset = CGSize.Empty
            };
            backdrop.InsertSublayerBelow(flare, edge);
            Flash(flare, "opacity", 0, .8f * light);
            Flash(flare, "transform.scale.x", .5f, 1);
            Flash(aura, "opacity", .3f * bloom, cue.PeakOpacity * (AppPalette.IsLight ? .55f : 1));
            Flash(aura, "transform.scale", .82f, cue.PeakScale);
            Flash(halo, "opacity", .38f * bloom, cue.PeakOpacity * (AppPalette.IsLight ? .58f : 1));
            Flash(edge, "opacity", .45f, .9f);
            Flash(edge, "lineWidth", 2.02f, 2.57f);
            Flash(face, "lineWidth", RefillDisplay.CoreWidth, RefillDisplay.CoreWidth + .42f * cue.PeakOpacity);
            Comet(backdrop, half, duration, phase, cue);
        }
        return backdrop;
    }
}
