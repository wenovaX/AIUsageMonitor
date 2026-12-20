using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal sealed class WorkspaceGaugeDrawable : IDrawable
{
    private sealed record Meter(PathF Track, PathF? Fill, Color TrackColor, Color FillColor);

    private ProviderQuota? _upperQuota;
    private ProviderQuota? _lowerQuota;
    private WorkspaceProviderIdentity _identity = WorkspaceProviderIdentity.For(AiProvider.Codex);
    private bool _hasError;
    private RectF _geometryBounds;
    private Meter[] _meters = [];

    public void Update(ProviderQuota? upperQuota, ProviderQuota? lowerQuota, WorkspaceProviderIdentity identity, bool hasError)
    {
        _upperQuota = upperQuota;
        _lowerQuota = lowerQuota;
        _identity = identity;
        _hasError = hasError;
        _meters = [];
    }

    public void Draw(ICanvas canvas, RectF bounds)
    {
        float radius = Math.Min(bounds.Width, bounds.Height) * .5f - 5;
        if (radius < 15)
            return;

        float centerX = bounds.Left + bounds.Width * .5f;
        float centerY = bounds.Top + bounds.Height * .5f;
        canvas.StrokeSize = 3.5f;
        canvas.StrokeLineCap = LineCap.Round;

        if (_meters.Length == 0 || !_geometryBounds.Equals(bounds))
        {
            _geometryBounds = bounds;
            const float splitAngle = 14f;
            const float halfGap = 3.5f;
            // The two tracks share a circle and the gaps stay symmetric about its vertical axis.
            _meters = _upperQuota is not null && _lowerQuota is not null
                ? [CreateMeter(180 + splitAngle + halfGap, 180 - 2 * splitAngle - 2 * halfGap, _upperQuota, _identity.ShortArc),
                   CreateMeter(360 - splitAngle + halfGap, 180 + 2 * splitAngle - 2 * halfGap, _lowerQuota, _identity.LongArc)]
                : [CreateMeter(282, 336, _lowerQuota ?? _upperQuota, _lowerQuota is null && _upperQuota is not null ? _identity.ShortArc : _identity.LongArc)];
        }

        foreach (var meter in _meters)
        {
            canvas.StrokeColor = meter.TrackColor;
            canvas.DrawPath(meter.Track);
            if (meter.Fill is not null)
            {
                canvas.StrokeColor = meter.FillColor;
                canvas.DrawPath(meter.Fill);
            }
        }

        Meter CreateMeter(float startAngle, float sweep, ProviderQuota? quota, Color color)
        {
            var track = CreateArc(centerX, centerY, radius, startAngle, sweep);
            var remaining = !_hasError && quota is { Limit: > 0 }
                ? (float)Math.Clamp(1 - quota.Used / quota.Limit, 0, 1)
                : 0;
            var fill = remaining >= 1 ? track : remaining > 0
                ? CreateArc(centerX, centerY, radius, startAngle, sweep * remaining)
                : null;

            bool exhausted = !_hasError && quota is { Limit: > 0 } && quota.Used >= quota.Limit;
            return new Meter(track, fill, AppPalette.Get(exhausted ? "GaugeExhaustedTrack" : "GaugeTrack"),
                quota is null ? color : QuotaColor(quota, color));
        }
    }

    internal static Color QuotaColor(ProviderQuota quota, Color serviceColor)
    {
        if (quota.Limit <= 0)
            return serviceColor;

        double usedFraction = quota.Used / quota.Limit;
        return usedFraction >= 1 ? AppPalette.Get("Danger")
            : usedFraction >= 0.8 ? AppPalette.Get("GaugeWarning")
            : usedFraction >= 0.5 ? AppPalette.Get("GaugeMedium")
            : serviceColor;
    }

    private static PathF CreateArc(float x, float y, float radius, float startAngle, float sweep)
    {
        var path = new PathF();
        int segments = Math.Max(1, (int)MathF.Ceiling(sweep / 4));
        for (int i = 0; i <= segments; i++)
        {
            float radians = (startAngle + sweep * i / segments) * MathF.PI / 180;
            float pointX = x + radius * MathF.Cos(radians);
            float pointY = y + radius * MathF.Sin(radians);
            if (i == 0)
                path.MoveTo(pointX, pointY);
            else
                path.LineTo(pointX, pointY);
        }
        return path;
    }
}
