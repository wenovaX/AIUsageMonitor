using Microsoft.Maui.Animations;

namespace AIUsageMonitor.PlatformImplementations;

// MAUI 10.0.41 PlatformTicker subscribes to CompositionTarget.Rendering,
// but inherits IsRunning from Ticker, which only checks its unused timer.
// Multiple concurrent animations must share exactly one Rendering subscription.
internal sealed class WindowAnimationTicker : PlatformTicker, IDisposable
{
    private bool _attached;
    public override bool IsRunning => _attached;

    public override void Start()
    {
        if (_attached) return;
        base.Start();
        _attached = true;
    }

    public override void Stop()
    {
        if (!_attached) return;
        base.Stop();
        _attached = false;
    }

    public void Dispose()
    {
        Stop();
        Fire = null;
    }
}
