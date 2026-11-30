using System.Reflection;

namespace AIUsageMonitor.Services;

internal static class AppRelease
{
    public static string Version { get; } = typeof(AppRelease).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "ApplicationDisplayVersion").Value!;
}
