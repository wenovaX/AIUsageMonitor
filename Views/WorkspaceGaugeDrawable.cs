using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

// The two right-facing tracks have different lengths. Measure each independently.
internal sealed class WorkspaceGaugeDrawable : IDrawable
{
    internal enum QuotaBand { Normal, Medium, Warning, Exhausted }

    internal static QuotaBand Band(ProviderQuota quota) =>
        (quota.Limit <= 0 ? 0 : quota.Used / quota.Limit) switch
        {
            >= 1 => QuotaBand.Exhausted,
            >= .8 => QuotaBand.Warning,
            >= .5 => QuotaBand.Medium,
            _ => QuotaBand.Normal
        };

    internal static Color QuotaColor(ProviderQuota quota, Color serviceColor) => Band(quota) switch
    {
        QuotaBand.Exhausted => AppPalette.Get("Danger"),
        QuotaBand.Warning => AppPalette.Get("GaugeWarning"),
        QuotaBand.Medium => AppPalette.Get("GaugeMedium"),
        _ => serviceColor
    };

#if WINDOWS
    internal const int Inset = 10, Gap = 17, Start = 98, End = 162;
    private const int OuterRadius = 13, InnerRadius = 8;
    private const float StrokeScale = .84f;
#else
    internal const int Inset = 12, Gap = 21, Start = 118, End = 202;
    private const int OuterRadius = 16, InnerRadius = 10;
    private const float StrokeScale = 1;
#endif
    private const int CornerSteps = 16;
    // Starting point, three straight segments and two rounded corners.
    internal const int MaxPoints = 4 + 2 * CornerSteps;
    internal readonly record struct Meter(float Remaining, Color Ink, Color? StatusTrack);
    internal float PlanWeight { get; set; }
    internal Color EmptyTrack { get; set; } = Colors.Transparent;
    internal Meter[] Meters { get; set; } = [];
    internal Meter[]? Previous { get; set; }
    internal float Progress { get; set; }
    // Independent phases keep neighboring cards and the two tracks out of lockstep.
    internal readonly double[] GlowPhases = [Random.Shared.NextDouble(), Random.Shared.NextDouble()];

    // Only the UI thread draws a given tile. Keep one track and fill per row,
    // reusing the PathF while its segment count stays the same.
    private readonly Stroke[] _strokes = new Stroke[CardMetrics.Rows * 2];

    private struct Stroke
    {
        private PathF? _path;
        private float _width, _height, _fraction;

        internal void Draw(ICanvas canvas, RectF bounds, int row, float fraction, Color color)
        {
            if (fraction <= 0) return;
            if (_path == null || _width != bounds.Width || _height != bounds.Height || fraction != _fraction)
            {
                Span<PointF> buffer = stackalloc PointF[MaxPoints];
                int count = Trace(buffer, bounds.Width, bounds.Height, row, fraction);
                if (count == 0) return;
                if (_path == null || _path.LastPointIndex + 1 != count)
                {
                    _path = new PathF();
                    _path.MoveTo(buffer[0]);
                    for (int i = 1; i < count; i++) _path.LineTo(buffer[i]);
                }
                else
                {
                    for (int i = 0; i < count; i++) _path.SetPoint(i, buffer[i]);
                }
                _width = bounds.Width;
                _height = bounds.Height;
                _fraction = fraction;
            }
            canvas.StrokeColor = color;
            canvas.DrawPath(_path);
        }
    }

    public void Draw(ICanvas canvas, RectF bounds)
    {
        canvas.StrokeLineCap = LineCap.Round;
        canvas.StrokeSize = ((Meters.Length == 1 ? 7 : 5) + PlanWeight) * StrokeScale;
        for (int i = 0; i < Meters.Length; ++i)
        {
            int index = Meters.Length - 1 - i;
            var meter = Meters[index];
            _strokes[2 * i].Draw(canvas, bounds, i, 1, meter.StatusTrack ?? EmptyTrack);
            float remaining = meter.Remaining;
            if (Previous is { } previous && previous.Length == Meters.Length)
                remaining += (previous[index].Remaining - remaining) * (1 - Progress);
            _strokes[2 * i + 1].Draw(canvas, bounds, i, remaining, meter.Ink);
        }
#if WINDOWS
        DrawTrails(canvas, bounds);
#if DOCUMENTATION_PREVIEW
        TrackFrames++;
#endif
#endif
    }

#if WINDOWS
#if DOCUMENTATION_PREVIEW
    internal static long TrackFrames, ReadoutFrames;
#endif
    // Win2D retains this transparent surface between bursts. A drifting dash
    // does not need to paint every digit, bloom and outline again.
    internal sealed class Readout(WorkspaceGaugeDrawable owner) : IDrawable
    {
        public void Draw(ICanvas canvas, RectF bounds)
        {
#if DOCUMENTATION_PREVIEW
            ReadoutFrames++;
#endif
            canvas.StrokeLineCap = LineCap.Round;
            owner.DrawReadouts(canvas, bounds);
            if (owner.Running) owner.DrawRefresh(canvas, bounds);
        }
    }

    internal bool Running;
    internal bool RedrawReadout { get; private set; }
    internal bool RedrawTrack { get; private set; }
    internal double Seconds { get; private set; }

    internal int Advance(double seconds, int interval)
    {
        // Wake a resting gauge just before its next flash. Keep the fast clock
        // for the final frame too, so the comet clears before the next pause.
        double delta = Seconds > 0 ? seconds - Seconds : 0;
        Seconds = seconds;
        RedrawReadout = Running;
        RedrawTrack = false;
        for (int i = 0; i < Meters.Length; i++)
        {
            var mark = Marks[i];
            if (!mark.HasGlow) continue;
            RedrawTrack |= mark.Drift;
            double cycle = mark.Cue.Cycle;
            RedrawReadout |= GlowPhases[i] * cycle < CardMotion.BurstEnd;
            GlowPhases[i] = (GlowPhases[i] + delta / cycle) % 1;
            double t = GlowPhases[i] * cycle;
            RedrawReadout |= t < CardMotion.BurstEnd;
            int next = t < CardMotion.BurstEnd ? 25 : Math.Max(25, (int)((cycle - t) * 1000) - 20);
            interval = Math.Min(interval, next);
        }
        return interval;
    }

    internal void StopMotion()
    {
        Seconds = 0;
        Running = false;
    }

    private readonly Stroke[] _trails = new Stroke[CardMetrics.Rows];
    private readonly (Color? Ink, float Opacity, Color? Paint)[] _trailPaint = new (Color?, float, Color?)[CardMetrics.Rows];
    private readonly PathF _sweep = new();
    private Color? _refreshInk;
    private Color _sweepGlow = Colors.Transparent, _sweepCore = Colors.Transparent;
    private readonly (string? Text, PathF? Path)[] _digits = new (string?, PathF?)[CardMetrics.Rows];
    internal RefillMark[] Marks { get; } = new RefillMark[CardMetrics.Rows];
    internal Color RefillInk { get; set; } = Colors.Transparent;
    internal Color DigitBackground { get; set; } = Colors.Transparent;
    // MAUI scales dashes by stroke width. Match the three-point dash on Catalyst.
    private static readonly float[] Dashes = [1.65f, 2.75f];

    private void DrawTrails(ICanvas canvas, RectF bounds)
    {
        for (int i = 0; i < Meters.Length; i++)
        {
            var mark = Marks[i];
            if (!mark.HasTrail) continue;
            int row = Meters.Length - i - 1;
            canvas.SaveState();
            canvas.StrokeDashPattern = Dashes;
            canvas.StrokeSize = mark.TrailWidth;
            if (mark.Drift)
                canvas.StrokeDashOffset = (float)(Seconds / mark.DriftPeriod % 1 * (Dashes[0] + Dashes[1]));
            ref var paint = ref _trailPaint[row];
            if (paint.Ink != RefillInk || paint.Opacity != mark.TrailOpacity)
                paint = (RefillInk, mark.TrailOpacity, RefillInk.WithAlpha(mark.TrailOpacity));
            _trails[row].Draw(canvas, bounds, row, mark.Fraction, paint.Paint!);
            canvas.RestoreState();
        }
    }

    private void DrawReadouts(ICanvas canvas, RectF bounds)
    {
        Span<PointF> points = stackalloc PointF[MaxPoints];
        PointF? inner = null;
        for (int i = 0; i < Meters.Length; i++)
        {
            var mark = Marks[i];
            if (!mark.Visible) continue;
            int row = Meters.Length - i - 1;
            int count = Trace(points, bounds.Width, bounds.Height, row, mark.Fraction);
            if (count == 0) continue;
            var tip = points[count - 1];
            double t = Seconds > 0 ? GlowPhases[i] * mark.Cue.Cycle : 0;
            string label = mark.Label!;
            ref var digits = ref _digits[row];
            if (digits.Text != label)
                digits = (label, RefillDisplay.Create(label));
            var center = RefillDisplay.Center(tip, label.Length, bounds.Width, row, inner);
            if (row == 1) inner = center;
            DrawCountdown(canvas, center, label.Length, digits.Path!, mark, t);
        }
    }

    private void DrawCountdown(ICanvas canvas, PointF center, int length, PathF digits, RefillMark mark, double time)
    {
        canvas.SaveState();
        canvas.Translate(center.X, center.Y);
        canvas.Scale(RefillDisplay.Scale, RefillDisplay.Scale);
        canvas.StrokeLineJoin = LineJoin.Round;

        // Keep a solid core under the moving light.
        canvas.StrokeColor = DigitBackground;
        canvas.StrokeSize = 4.6f;
        canvas.DrawPath(digits);
        var cue = mark.Cue;
        var ink = AppPalette.Get(cue.DigitRole);
        if (!mark.HasGlow)
        {
            canvas.StrokeColor = ink;
            canvas.StrokeSize = RefillDisplay.CoreWidth;
            canvas.DrawPath(digits);
            canvas.RestoreState();
            return;
        }
        var glow = AppPalette.Get(cue.GlowRole);
        float shine = cue.Light;
        float bloom = RefillDisplay.Bloom(shine, AppPalette.IsLight);
        float flash = CardMotion.Flash(time);
        float spread = .82f + (cue.PeakScale - .82f) * flash;
        float radiance = .60f * bloom + (AppPalette.IsLight ? .62f : 1.40f) * cue.PeakOpacity * flash;
        float half = RefillDisplay.HalfWidth(length);
        float clearance = RefillDisplay.TextClearance(center);
        float radius = (.8f * half + 12 + 6 * shine) * spread;
        float shift = Math.Max(0, radius - 1.36f * clearance) * .5f;
        for (int i = 6; i > 0; --i)
        {
            float t = i / 6f;
            float ry = (11 + 5 * shine) * t * spread;
            float rx = (radius - shift) * t;
            canvas.FillColor = glow.WithAlpha(radiance * (.21f - .18f * t));
            canvas.FillEllipse(shift * t - rx, -ry, 2 * rx, 2 * ry);
        }
        if (flash > 0)
        {
            // A quick horizontal glint expands behind the digits, never over their faces.
            float width = Math.Min(clearance, cue.FlareWidth) * (.5f + .5f * flash);
            canvas.FillColor = glow.WithAlpha(.63f * flash * shine);
            canvas.FillEllipse(-width, -1.35f, width * 2, 2.7f);
            canvas.FillColor = ink.WithAlpha(.72f * flash * shine);
            canvas.FillEllipse(-width, -.5f, width * 2, 1);
        }
        if (time > CardMotion.LapStart && time < CardMotion.BurstEnd)
            DrawComet(canvas, half, time, cue, glow, ink);
        bloom = .7f * bloom + flash * cue.PeakOpacity;
        canvas.StrokeColor = glow.WithAlpha(.21f * bloom);
        canvas.StrokeSize = 4.2f;
        canvas.DrawPath(digits);
        canvas.StrokeColor = glow.WithAlpha(.48f * bloom);
        canvas.StrokeSize = 2.1f;
        canvas.DrawPath(digits);
        // Cut a narrow dark (or light) edge through the flash for contrast.
        canvas.StrokeColor = DigitBackground.WithAlpha(.45f + .45f * flash);
        canvas.StrokeSize = 2.02f + .55f * flash;
        canvas.DrawPath(digits);
        canvas.StrokeColor = ink;
        canvas.StrokeSize = RefillDisplay.CoreWidth + .42f * flash * cue.PeakOpacity;
        canvas.DrawPath(digits);
        canvas.RestoreState();
    }

    private void DrawComet(ICanvas canvas, float half, double time, RefillCue cue, Color glow, Color ink)
    {
        float head = CardMotion.Lap(time);
        float tail = CardMotion.Lap(time - cue.TailDelay);
        if (head <= tail) return;
        canvas.SaveState();
        canvas.Scale(cue.OrbitScale, cue.OrbitScale);
        var point = RefillDisplay.Orbit(half, tail);
        for (int i = 1; i <= 10; i++)
        {
            float f = i / 10f;
            var next = RefillDisplay.Orbit(half, tail + (head - tail) * f);
            canvas.StrokeColor = glow.WithAlpha(.9f * f);
            canvas.StrokeSize = .45f + (cue.TailWidth - .45f) * f;
            canvas.DrawLine(point.X, point.Y, next.X, next.Y);
            point = next;
        }
        float strength = Math.Min(1, (head - tail) * 12);
        canvas.FillColor = glow.WithAlpha(.32f * strength);
        canvas.FillCircle(point.X, point.Y, 2.75f * cue.HeadRadius);
        canvas.FillColor = glow.WithAlpha(.8f * strength);
        canvas.FillCircle(point.X, point.Y, 1.5f * cue.HeadRadius);
        canvas.FillColor = ink.WithAlpha(strength);
        canvas.FillCircle(point.X, point.Y, cue.HeadRadius);
        canvas.RestoreState();
    }

    private void DrawRefresh(ICanvas canvas, RectF bounds)
    {
        // Sample a short moving segment on the same curve as the quota fill.
        float head = 1.065f * (1 - (float)(Seconds / CardMotion.Sweep % 1));
        Span<PointF> points = stackalloc PointF[MaxPoints];
        var ink = AppPalette.Get("GaugeRefreshLight");
        if (_refreshInk != ink)
        {
            _refreshInk = ink;
            _sweepGlow = ink.WithAlpha(.15f);
            _sweepCore = ink.WithAlpha(.82f);
        }
        for (int row = 0; row < Meters.Length; row++)
        {
            bool create = _sweep.LastPointIndex < 6;
            for (int j = 0; j <= 6; j++)
            {
                int n = Trace(points, bounds.Width, bounds.Height, row, Math.Clamp(head - j * .065f / 6, 0, 1));
                if (n == 0) return;
                if (!create) _sweep.SetPoint(j, points[n - 1]);
                else if (j == 0) _sweep.MoveTo(points[n - 1]);
                else _sweep.LineTo(points[n - 1]);
            }
            canvas.StrokeColor = _sweepGlow;
            canvas.StrokeSize = 4.4f;
            canvas.DrawPath(_sweep);
            canvas.StrokeColor = _sweepCore;
            canvas.StrokeSize = 2;
            canvas.DrawPath(_sweep);
        }
    }
#endif

    internal static int Trace(Span<PointF> points, float width, float height, int i, float fraction)
    {
        float y = Inset + Gap * i;
        float right = width - y;
        float bottom = height - y;
        float radius = i == 0 ? OuterRadius : InnerRadius;
        if (right <= End + radius || bottom <= y + radius * 2) return 0;
        float horizontal = right - radius - Start;
        float lower = right - radius - End;
        float vertical = bottom - y - 2 * radius;
        float length = (horizontal + lower + vertical + MathF.PI * radius) * fraction;
        int count = 0;
        points[count++] = new(End, bottom);
        points[count++] = new(End + Math.Min(length, lower), bottom);
        length -= lower;
        if (length <= 0) return count;
        Corner(points, ref count, right - radius, bottom - radius, MathF.PI / 2, radius, length);
        length -= MathF.PI * radius / 2;
        if (length <= 0) return count;
        points[count++] = new(right, bottom - radius - Math.Min(length, vertical));
        length -= vertical;
        if (length <= 0) return count;
        Corner(points, ref count, right - radius, y + radius, 0, radius, length);
        length -= MathF.PI * radius / 2;
        if (length > 0) points[count++] = new(right - radius - Math.Min(length, horizontal), y);
        return count;
    }

    private static void Corner(Span<PointF> points, ref int count, float x, float y, float angle, float radius, float length)
    {
        float sweep = Math.Min(length / radius, MathF.PI / 2);
        for (int step = 1; step <= CornerSteps; step++)
        {
            float a = angle - sweep * step / CornerSteps;
            points[count++] = new(x + radius * MathF.Cos(a), y + radius * MathF.Sin(a));
        }
    }
}
