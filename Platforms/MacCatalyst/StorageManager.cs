#if MAC_PERSONAL
using Foundation;
using System.Diagnostics;

namespace AIUsageMonitor.Services;

internal static class StorageManager
{
    private static StorageSession? _session;
    internal static StorageSession Session => _session ?? throw new InvalidOperationException();
    internal static StorageMode Mode => Session.Mode;
    internal static string UserDataDirectory => Session.UserDataDirectory;
    internal static string GetUserDataDirectory(StorageMode mode, string? parent) =>
        Session.Resolve(new StorageLocation(mode, parent));

    private const string Relaunch = "--storage-relaunch";

    internal static bool Start()
    {
        var retry = Environment.GetCommandLineArgs().Contains(Relaunch);
        var timer = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                _session = new StorageSession(StorageLocation.DefaultMacParent, NSBundle.MainBundle.BundlePath);
                return true;
            }
            catch (StorageBusyException) when (retry && timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                Thread.Sleep(80); // The old process holds the selector lock until it exits.
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Storage initialization failed ({ex.GetType().Name})");
                return false;
            }
        }
    }

    internal static async Task<bool> RestartAsync()
    {
        try
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            foreach (var value in new[] { "-n", NSBundle.MainBundle.BundlePath, "--args", Relaunch })
                start.ArgumentList.Add(value);
            using var process = Process.Start(start) ?? throw new IOException();
            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }
        catch { return false; }
    }
}
#endif
