using System.Diagnostics;
using AIUsageMonitor.PlatformAbstractions;

namespace AIUsageMonitor.PlatformImplementations;

internal sealed class UnixCliPlatform : ICliPlatform
{
    public string CodexMissingKey => IsMac ? "errors.codex_cli_missing_mac" : "errors.codex_cli_missing";
    public bool AllowsSharedAgyLogin => false;
    private static bool IsMac => OperatingSystem.IsMacCatalyst() || OperatingSystem.IsMacOS();

    public string? FindExecutable(CliTool tool)
    {
        if (OperatingSystem.IsWindows() || !IsMac) return null;
        foreach (var path in Candidates(tool))
        {
            if (!File.Exists(path)) continue;
            const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            if (tool == CliTool.Antigravity || (File.GetUnixFileMode(path) & execute) != 0) return path;
        }
        return null;
    }

    private static IEnumerable<string> Candidates(CliTool tool)
    {
        string name;
        switch (tool)
        {
            case CliTool.Codex:
                name = "codex";
                yield return "/opt/homebrew/bin/codex";
                yield return "/usr/local/bin/codex";
                yield return "/Applications/Codex.app/Contents/Resources/codex";
                yield return "/Applications/ChatGPT.app/Contents/Resources/codex-cli/CodexCLI.app/Contents/MacOS/codex";
                break;
            case CliTool.Antigravity:
                name = "agy";
#if MACCATALYST
                yield return Path.Combine(Foundation.NSBundle.MainBundle.BundlePath, "Contents", "Helpers", name);
#endif
                yield return "/opt/homebrew/bin/agy";
                yield return "/usr/local/bin/agy";
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (Path.IsPathFullyQualified(home)) yield return Path.Combine(home, ".local", "bin", name);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(tool));
        }
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (Path.IsPathFullyQualified(directory)) yield return Path.Combine(directory, name);
    }

    public void ConfigureProcess(CliTool tool, ProcessStartInfo start, string? profile)
    {
        // Finder doesn't inherit a login shell's PATH. npm shims use /usr/bin/env node.
        if (tool == CliTool.Codex && IsMac)
            start.Environment["PATH"] = $"{Path.GetDirectoryName(start.FileName)}:/opt/homebrew/bin:/usr/local/bin:/usr/bin:/bin";
        if (OperatingSystem.IsMacCatalyst() && profile == null)
            start.WorkingDirectory = Path.GetTempPath();
    }

    public void CreateProfileDirectory(CliTool tool, string path)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        AIUsageMonitor.Services.StorageLocation.RequireActiveStore();
        Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public bool IsProfileBusy(IOException error) => false;
}
