#if WINDOWS_PROJECTS
using System.Diagnostics;

namespace AIUsageMonitor.Services;

// Each API project owns a disposable CLI home outside OAuth and workspace paths.
internal sealed class ApiTerminalProfiles(string directory)
{
    private string Root => Path.Combine(AppDataPaths.DataDirectory, directory);

    internal string Home(Guid accountId)
    {
        if (accountId == Guid.Empty) throw new InvalidDataException();
        var home = Path.Combine(Root, accountId.ToString("N"));
        if (!Path.IsPathFullyQualified(home)) throw new InvalidDataException();
        for (DirectoryInfo? dir = new(home); dir != null; dir = dir.Parent)
            if (dir.LinkTarget != null || (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw new IOException("Unexpected API profile link.");
        return home;
    }

    internal void RequireIdle(Guid accountId)
    {
        if (WindowsCliTerminal.IsBusy(Home(accountId))) throw new TerminalBusyException();
    }

    // The caller owns the account reservation and has confirmed removal.
    internal void Remove(Guid accountId)
    {
        StorageLocation.RequireActiveStore();
        RequireIdle(accountId);
        var home = Home(accountId);
        if (!Directory.Exists(home)) return;
        if (!WindowsCliTerminal.IsDirectDirectory(home)) throw new IOException("Unexpected API profile.");
        Directory.Delete(home, recursive: true);
    }

    internal bool AnyBusy
    {
        get
        {
            try
            {
                if (new DirectoryInfo(Root).LinkTarget != null) return true;
                return Directory.EnumerateDirectories(Root).Any(dir =>
                    Guid.TryParseExact(Path.GetFileName(dir), "N", out var id) && id != Guid.Empty &&
                    WindowsCliTerminal.IsBusy(Home(id)));
            }
            catch (DirectoryNotFoundException) { return false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
    }

    // Keep the isolated profile fields supplied by CliProcess and basic console/tool
    // settings. Never inherit proxy, custom CA, endpoint, credential or preload overrides.
    private static readonly HashSet<string> AllowedEnvironment = new(StringComparer.OrdinalIgnoreCase)
    {
        "SystemRoot", "SystemDrive", "windir", "ComSpec", "OS", "PATH", "PATHEXT",
        "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "ProgramData", "PROCESSOR_ARCHITECTURE",
        "NUMBER_OF_PROCESSORS", "LANG", "TERM", "NO_COLOR",
        "CODEX_HOME", "CODEX_SQLITE_HOME", "AGY_CLI_DISABLE_AUTO_UPDATE", "AGY_CLI_FORCE_FILE_TOKEN_STORAGE",
        "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA", "HOME",
        "XDG_CONFIG_HOME", "XDG_STATE_HOME", "XDG_CACHE_HOME", "XDG_DATA_HOME", "TEMP", "TMP", "TMPDIR"
    };

    internal static void RestrictEnvironment(ProcessStartInfo start)
    {
        foreach (var name in start.Environment.Keys.ToArray())
            if (!AllowedEnvironment.Contains(name)) start.Environment.Remove(name);
    }
}
#endif
