#if MAC_PERSONAL || WINDOWS_PROJECTS
#if WINDOWS_PROJECTS
using NativeTerminal = AIUsageMonitor.Services.WindowsCliTerminal;
#else
using NativeTerminal = AIUsageMonitor.Services.MacCliTerminal;
#endif

namespace AIUsageMonitor.Services;

// Shared validation and launch flow. The OS owns the console and the profile lease.
internal static class DesktopTerminal
{
    internal static string Project(string selected, bool managed = false) => NativeTerminal.Project(selected, managed);

    internal static async Task<TerminalRun> StartAsync(AiProvider provider, string executable, string home,
        string[] folders, bool managed, Func<Task> check, CancellationToken token, TerminalLaunchOptions? options = null)
    {
#if WINDOWS_PROJECTS
        return await NativeTerminal.StartAsync(provider, executable, home, folders, managed, check, token, options);
#else
        var run = await NativeTerminal.StartAsync(provider, executable, home, folders, managed, check, token, options);
        return new(WaitAsync(run));
#endif
    }

#if MAC_PERSONAL
    internal static async Task<bool> WaitAsync(Stream stream)
    {
        using (stream)
        {
            var status = new byte[1];
            try { return await stream.ReadAsync(status) == 1 && status[0] == '1'; }
            catch (IOException) { return false; } // Closed by the user.
        }
    }
#endif
}
#endif
