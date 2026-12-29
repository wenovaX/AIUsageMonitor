using AIUsageMonitor.PlatformAbstractions;

namespace AIUsageMonitor.PlatformImplementations;

internal static class CliPlatform
{
    // The static agy entry points and the DI container share this stateless adapter.
    // A plain net10 test host can run the fixture executables without MAUI.
    internal static ICliPlatform Current { get; } =
        OperatingSystem.IsWindows() ? new WindowsCliPlatform() : new UnixCliPlatform();
}
