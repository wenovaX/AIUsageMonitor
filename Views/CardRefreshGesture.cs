using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

// The menu opens on the first click. Subsequent clicks can land on its backdrop.
internal struct CardRefreshGesture
{
    internal enum Result { Started, Continued, Refresh }
    internal const int Tolerance = 8;
    private const int MaxDurationMs = 650;
    private (AiProvider Provider, string Id) _key;
    private double _x, _y;
    private long _start;
    private int _count;

    internal Result Click((AiProvider Provider, string Id) key, double x, double y, long now)
    {
        if (_count == 0 || _key != key || now - _start is < 0 or > MaxDurationMs ||
            Math.Abs(x - _x) > Tolerance || Math.Abs(y - _y) > Tolerance)
        {
            _key = key;
            _x = x;
            _y = y;
            _start = now;
            _count = 1;
            return Result.Started;
        }
        if (++_count < 3) return Result.Continued;
        this = default;
        return Result.Refresh;
    }
}
