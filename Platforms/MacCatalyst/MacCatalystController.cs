using AIUsageMonitor.PlatformAbstractions;

namespace AIUsageMonitor.PlatformImplementations;

internal sealed class MacCatalystController : BasePlatformController
{
    public override void Initialize(Window window)
    {
        base.Initialize(window);
        window.MinimumWidth = 780;
        window.MinimumHeight = 650;
        window.Width = 1120;
        window.Height = 760;
        window.Destroying += OnDestroying;
    }

    private void OnDestroying(object? sender, EventArgs args)
    {
        if (MainWindow is { } window)
            window.Destroying -= OnDestroying;
        _ = MacCallback.RunAsync(RaiseExitingAsync);
    }
}
