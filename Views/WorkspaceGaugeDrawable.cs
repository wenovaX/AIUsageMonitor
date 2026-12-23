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
    internal const int Inset = 10, Gap = 18, Start = 98, End = 167;
#else
    internal const int Inset = 12, Gap = 21, Start = 118, End = 202;
#endif
    private const int CornerSteps = 16;
    // Starting point, three straight segments and two rounded corners.
    internal const int MaxPoints = 4 + 2 * CornerSteps;
    internal readonly record struct Meter(float Remaining, Color Ink, Color? StatusTrack);
    internal Color EmptyTrack { get; set; } = Colors.Transparent;
    internal Meter[] Meters { get; set; } = [];
    internal Meter[]? Previous { get; set; }
    internal float Progress { get; set; }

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
        canvas.StrokeSize = Meters.Length == 1 ? 7 : 5;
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
        DrawRefillMarks(canvas, bounds);
        if (Queued || Running) DrawRefresh(canvas, bounds);
#endif
    }

#if WINDOWS
    internal readonly record struct RefillMark(float Fraction, float Strength, float? Pulse, bool Breathe, bool Moves);
    internal bool Running, Queued;
    internal double Seconds;
    private readonly Stroke[] _trails = new Stroke[CardMetrics.Rows];
    private readonly PathF _sweep = new();
    private static readonly PathF Star = CreateStar();
    private static PathF CreateStar()
    {
        var star = new PathF();
        star.MoveTo(-.68f, 0);
        star.QuadTo(-.31f, -.31f, 0, -1);
        star.QuadTo(.31f, -.31f, 1.65f, 0);
        star.QuadTo(.31f, .31f, 0, 1);
        star.QuadTo(-.31f, .31f, -.68f, 0);
        star.Close();
        return star;
    }
    internal RefillMark[] Marks { get; } = new RefillMark[CardMetrics.Rows];
    internal Color RefillInk { get; set; } = Colors.Transparent;
    internal Color GlowInk { get; set; } = Colors.Transparent;
    internal Color StarInk { get; set; } = Colors.Transparent;
    // MAUI scales dashes by stroke width. Match the three-point dash on Catalyst.
    private static readonly float[] Dashes = [1.65f, 2.75f];

    private void DrawRefillMarks(ICanvas canvas, RectF bounds)
    {
        Span<PointF> points = stackalloc PointF[MaxPoints];
        canvas.SaveState();
        for (int i = 0; i < Meters.Length; i++)
        {
            var mark = Marks[i];
            if (mark.Fraction <= 0) continue;
            int row = Meters.Length - i - 1;
            int count = Trace(points, bounds.Width, bounds.Height, row, mark.Fraction);
            if (count == 0) continue;
            var tip = points[count - 1];
            if (mark.Strength > .12f)
            {
                canvas.SaveState();
                canvas.StrokeDashPattern = Dashes;
                canvas.StrokeSize = 1 + mark.Strength;
                if (mark.Moves)
                {
                    double period = (mark.Pulse.HasValue ? CardMotion.FastDrift : CardMotion.Drift)
                        + 1.6 * (1 - mark.Strength);
                    canvas.StrokeDashOffset = (float)(Seconds / period % 1 * (Dashes[0] + Dashes[1]));
                }
                _trails[row].Draw(canvas, bounds, row, mark.Fraction,
                    RefillInk.WithAlpha(mark.Strength * .85f));
                canvas.RestoreState();
            }
            var previous = points[count - 2];
            float angle = MathF.Atan2(tip.Y - previous.Y, tip.X - previous.X);
            DrawSpotlight(canvas, tip, angle, mark);
        }
        canvas.RestoreState();
    }

    private void DrawSpotlight(ICanvas canvas, PointF tip, float angle, RefillMark mark)
    {
        float intensity = mark.Pulse ?? 0;
        float brightness = .12f + .88f * mark.Strength;
        float scale = .55f + .45f * mark.Strength;
        float size = (5.5f + 2.5f * intensity) * scale;
        float pulse = 0;
        if (mark.Moves && mark.Pulse.HasValue)
        {
            double period = mark.Breathe ? CardMotion.RefillBreath +
                (CardMotion.RefillBreathNear - CardMotion.RefillBreath) * intensity : CardMotion.RefillPulse;
            pulse = (float)(.5 - .5 * Math.Cos(Math.PI * Seconds / period));
        }
        float halo = mark.Breathe && mark.Pulse.HasValue && mark.Moves
            ? CardMotion.HaloMaxScale - pulse * (CardMotion.HaloMaxScale - CardMotion.HaloMinScale) : 1;
        canvas.SaveState();
        canvas.Translate(tip.X, tip.Y);
        canvas.Rotate(angle * 180 / MathF.PI);
        // Feather the pool of light without changing the solid track's opacity.
        float light = brightness * (AppPalette.IsLight ? .65f : 1f) * (.45f + .45f * intensity);
        for (int i = 12; i > 0; i--)
        {
            float t = i / 12f;
            canvas.FillColor = GlowInk.WithAlpha(light * (1 - .58f * pulse) * .32f * (1 - t * .94f));
            canvas.FillCircle(0, 0, 14 * scale * t * halo);
        }
        canvas.Scale(size, size);
        canvas.FillColor = StarInk.WithAlpha(brightness * (1 - pulse * (.52f - .1f * intensity)));
        canvas.FillPath(Star);
        canvas.RestoreState();
    }

    private void DrawRefresh(ICanvas canvas, RectF bounds)
    {
        if (Queued)
        {
            var accent = AppPalette.Get("Accent");
            for (int i = 0; i < 3; i++)
            {
                float alpha = .59f - .35f * (float)Math.Cos(Math.PI * (Seconds + (2 - i) * .23) / CardMotion.QueuePulse);
                canvas.FillColor = accent.WithAlpha(alpha);
                canvas.FillCircle(bounds.Width / 2 - 1 + (i - 1) * 9, bounds.Height / 2 + 15, 1.8f);
            }
            return;
        }
        // Sample a short moving segment on the same curve as the quota fill.
        float head = 1.065f * (1 - (float)(Seconds / CardMotion.Sweep % 1));
        Span<PointF> points = stackalloc PointF[MaxPoints];
        canvas.StrokeColor = AppPalette.Get("GaugeRefreshLight").WithAlpha(.85f);
        canvas.StrokeSize = 2.5f;
        for (int row = 0; row < Meters.Length; row++)
        {
            bool create = _sweep.LastPointIndex < 6;
            for (int j = 0; j <= 6; j++)
            {
                int n = Trace(points, bounds.Width, bounds.Height, row, Math.Clamp(head - j * .065f / 6, 0, 1));
                if (n == 0) break;
                if (!create) _sweep.SetPoint(j, points[n - 1]);
                else if (j == 0) _sweep.MoveTo(points[n - 1]);
                else _sweep.LineTo(points[n - 1]);
            }
            if (_sweep.LastPointIndex > 0) canvas.DrawPath(_sweep);
        }
    }
#endif

    internal static int Trace(Span<PointF> points, float width, float height, int i, float fraction)
    {
        float y = Inset + Gap * i;
        float right = width - y;
        float bottom = height - y;
        float radius = i == 0 ? 16 : 10;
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
