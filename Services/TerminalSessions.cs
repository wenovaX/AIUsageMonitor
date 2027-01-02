#if MAC_PERSONAL || WINDOWS_PROJECTS
using System.Runtime.InteropServices;

namespace AIUsageMonitor.Services;

// The terminal owns the lock, not the monitor. A new monitor can recover it
// without trusting an old PID. Never unlink the locked inode while checking it.
internal static class TerminalSessions
{
    internal const string Marker = ".aiusage-terminal";

#if MAC_PERSONAL
    private const string SystemLibrary = "/usr/lib/libSystem.B.dylib";

    [DllImport(SystemLibrary, EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport(SystemLibrary, EntryPoint = "close")]
    private static extern int Close(int fd);

    [DllImport(SystemLibrary, EntryPoint = "flock")]
    private static extern int Lock(int fd, int operation);
#endif

    internal static bool HasHistory(Guid profile)
    {
        var home = LocalAppData.CheckedProfileDirectory(profile);
        return HasMarker(home) || Directory.Exists(Path.Combine(home, "sessions"));
    }

    internal static bool IsBusy(Guid profile)
    {
        string home;
        try { home = LocalAppData.CheckedProfileDirectory(profile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        return IsHomeBusy(home);
    }

    internal static bool HasMarker(string home) => File.Exists(Path.Combine(home, Marker));

#if WINDOWS_PROJECTS
    internal static bool IsHomeBusy(string home) => WindowsCliTerminal.IsBusy(home);
#else
    // Two probes in this process must not mistake each other's brief flock
    // for a running terminal. Never hold this lock across a filesystem open.
    private static readonly object ProbeLock = new();

    internal static bool IsHomeBusy(string home) => IsMarkerBusy(Path.Combine(home, Marker));

    internal static bool IsMarkerBusy(string path)
    {
        const int readNoFollow = 0x01000104; // Darwin O_CLOEXEC | O_NOFOLLOW | O_NONBLOCK | O_RDONLY
        const int exclusiveNonBlocking = 2 | 4;
        int fd = Open(path, readNoFollow);
        if (fd < 0) return Marshal.GetLastPInvokeError() != 2; // only ENOENT is unambiguously idle
        lock (ProbeLock)
        {
            try { return Lock(fd, exclusiveNonBlocking) != 0; }
            finally { Close(fd); }
        }
    }
#endif

    internal static bool AnyBusy
    {
        get
        {
            var root = Path.Combine(AppDataPaths.DataDirectory, "codex-profiles");
            try
            {
#if WINDOWS_PROJECTS
                if (GeminiTerminal.AnyBusy || OpenAiTerminal.AnyBusy) return true;
#endif
                return AntigravityProfiles.Current.AnyBusy || Directory.EnumerateDirectories(root).Any(path =>
                    Guid.TryParseExact(Path.GetFileName(path), "N", out var id) && IsBusy(id));
            }
            catch (DirectoryNotFoundException) { return false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
    }
}
#endif
