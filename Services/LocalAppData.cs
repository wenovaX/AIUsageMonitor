using System.Diagnostics;

namespace AIUsageMonitor.Services;

// Only the app's own userdata tree is disposable. Never follow a redirected parent.
internal static class LocalAppData
{
    internal static string ProfileDirectory(Guid id) =>
        Path.Combine(AppDataPaths.DataDirectory, "codex-profiles", id.ToString("N"));

    private static void RequireDirectory(string path)
    {
        if (new DirectoryInfo(path).LinkTarget is not null)
            throw new IOException("Unexpected symbolic link in application data path.");
    }

    internal static string CheckedProfileDirectory(Guid id)
    {
        RequireDirectory(Path.GetDirectoryName(AppDataPaths.UserDataDirectory)!);
        RequireDirectory(AppDataPaths.UserDataDirectory);
        RequireDirectory(AppDataPaths.DataDirectory);
        RequireDirectory(Path.Combine(AppDataPaths.DataDirectory, "codex-profiles"));
        var path = ProfileDirectory(id);
        RequireDirectory(path);
        return path;
    }

    internal static void DeleteProfile(Guid id)
    {
#if MAC_PERSONAL || WINDOWS_PROJECTS
        TerminalProtection.RequireIdle(id);
#endif
        StorageLocation.RequireActiveStore();
        var path = CheckedProfileDirectory(id);
        try { Directory.Delete(path, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }

    internal static void Reset()
    {
#if MAC_PERSONAL || WINDOWS_PROJECTS
        if (TerminalSessions.AnyBusy) throw new TerminalBusyException();
#endif
        StorageLocation.RequireActiveStore();
        var path = AppDataPaths.UserDataDirectory;
        RequireDirectory(Path.GetDirectoryName(path)!);
        RequireDirectory(path);
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

#if MACCATALYST
    internal static async Task ShowInFinderAsync()
    {
        var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
        start.ArgumentList.Add(AppDataPaths.DataDirectory);
        using var process = Process.Start(start) ?? throw new IOException();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new IOException();
    }
#endif
}
