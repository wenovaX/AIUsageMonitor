using AIUsageMonitor.Localization;

namespace AIUsageMonitor.Services;

internal static class CodexExecutable
{
    private static IEnumerable<string> MacCandidates()
    {
        yield return "/opt/homebrew/bin/codex";
        yield return "/usr/local/bin/codex";
        yield return "/Applications/Codex.app/Contents/Resources/codex";
        yield return "/Applications/ChatGPT.app/Contents/Resources/codex-cli/CodexCLI.app/Contents/MacOS/codex";
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (Path.IsPathFullyQualified(directory))
                yield return Path.Combine(directory, "codex");
    }

    internal static string FindExecutable()
    {
        if (OperatingSystem.IsMacCatalyst() || OperatingSystem.IsMacOS())
        {
            foreach (var candidate in MacCandidates())
            {
                if (File.Exists(candidate) && (File.GetUnixFileMode(candidate) &
                    (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0)
                    return candidate;
            }
            throw new InvalidOperationException(LocalizationManager.Text("errors.codex_cli_missing_mac"));
        }
        else if (OperatingSystem.IsWindows())
        {
            var standalone = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "OpenAI", "Codex", "bin", "codex.exe");
            if (File.Exists(standalone))
                return standalone;

            foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                var path = entry.Trim().Trim('"');
                if (!Path.IsPathFullyQualified(path))
                    continue;
                var executable = Path.Combine(path, "codex.exe");
                if (File.Exists(executable))
                    return executable;
            }

#if WINDOWS
            try
            {
                var packages = new global::Windows.Management.Deployment.PackageManager();
                foreach (var package in packages.FindPackagesForUser("", "OpenAI.Codex_2p2nqsd0c76g0"))
                {
                    var executable = Path.Combine(package.InstalledLocation.Path, "app", "resources", "codex.exe");
                    if (File.Exists(executable))
                        return executable;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                // The native CLI can still be installed separately.
            }
#endif
        }

        throw new InvalidOperationException(LocalizationManager.Text("errors.codex_cli_missing"));
    }
}
