using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.PlatformImplementations;
using AIUsageMonitor.Services;
using System.Diagnostics;

internal static class CliPlatformTests
{
    public static void Run(string root)
    {
        if (OperatingSystem.IsWindows() != (CliPlatform.Current is WindowsCliPlatform))
            throw new Exception("Wrong host CLI adapter");

        var executable = Environment.ProcessPath!;
        var home = Path.Combine(root, "한글 &'$; profile");
        var platform = CliPlatform.Current;
        var windows = new WindowsCliPlatform();
        if (OperatingSystem.IsWindows()) CheckAgyDiscovery(root);
        Reject<ArgumentOutOfRangeException>(() => windows.CreateProfileDirectory((CliTool)99, home));
        Reject<ArgumentException>(() => windows.CreateProfileDirectory(CliTool.Antigravity, "../profile"));
        Reject<ArgumentException>(() => CliProcess.Codex(platform, "codex", home, CodexCommand.Login));
        Reject<ArgumentException>(() => CliProcess.Codex(platform, executable, "../profile", CodexCommand.AppServer));
        Reject<ArgumentNullException>(() => CliProcess.Antigravity(platform, executable, null, AgyCommand.Login));
        Reject<ArgumentOutOfRangeException>(() => CliProcess.Codex(platform, executable, home, (CodexCommand)99));
        if (Directory.Exists(home)) throw new Exception("Rejected request created a profile");

        var version = CliProcess.Antigravity(platform, executable, null, AgyCommand.Version);
        if (version.ArgumentList is not ["--version"] || version.RedirectStandardInput ||
            version.WorkingDirectory != Path.GetDirectoryName(executable))
            throw new Exception("Unexpected version probe");
        CheckBackground(version);

        platform.CreateProfileDirectory(CliTool.Codex, home);
        if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(home) &
            (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
             UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
            throw new Exception("New profile is not user-private");

        var first = CliProcess.Codex(platform, executable, home, CodexCommand.AppServer);
        CheckBackground(first);
        if (!first.RedirectStandardInput || first.WorkingDirectory != home)
            throw new Exception("Codex server must receive a private input pipe and CWD");
        if (OperatingSystem.IsMacOS() && first.Environment["PATH"] !=
            $"{Path.GetDirectoryName(executable)}:/opt/homebrew/bin:/usr/local/bin:/usr/bin:/bin")
            throw new Exception("Mac launcher PATH missing");
        var second = CliProcess.Codex(windows, executable, home, CodexCommand.Login);
        second.Environment.TryGetValue("PATH", out var path);
        if (path != Environment.GetEnvironmentVariable("PATH"))
            throw new Exception("Windows inherited a Mac launcher PATH");
        Console.WriteLine("PASS CLI routing, private profile, absolute paths and rejected commands");
    }

    private static void CheckAgyDiscovery(string root)
    {
        var app = Directory.CreateDirectory(Path.Combine(root, "portable app")).FullName;
        var extracted = Path.Combine(root, ".net", AppBrand.FileStem, "extracted");
        if (WindowsCliPlatform.HostDirectory(Path.Combine(app, "AIDeck.exe"), extracted) != app ||
            WindowsCliPlatform.HostDirectory(Path.Combine(app, "AIUsageMonitor.exe"), extracted) != app ||
            WindowsCliPlatform.HostDirectory(null, extracted) != extracted ||
            WindowsCliPlatform.HostDirectory("relative/app.exe", extracted) != extracted)
            throw new Exception("Windows CLI lookup must use the host, never the extracted DLL or CWD");
        var known = Directory.CreateDirectory(Path.Combine(root, "known")).FullName;
        var fallback = Directory.CreateDirectory(Path.Combine(root, "fallback")).FullName;
        string neighbor = Path.Combine(app, "agy.exe");
        string installed = Path.Combine(known, "agy.exe");
        string onPath = Path.Combine(fallback, "agy.exe");
        File.WriteAllText(installed, "");
        File.WriteAllText(onPath, "");
        var previous = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = fallback;
            if (WindowsCliPlatform.FindAntigravity(".", [], ["."]) != null ||
                WindowsCliPlatform.FindAntigravity(app, [], []) != null)
                throw new Exception("CLI lookup searched the current working directory");
        }
        finally { Environment.CurrentDirectory = previous; }
        File.WriteAllText(neighbor, "not signed");
        if (WindowsCliPlatform.FindAntigravity(app, [known], [fallback]) != installed)
            throw new Exception("Lost the standard installation's priority");
        if (WindowsCliPlatform.FindAntigravity(app, [], [Path.Combine(app, ".")]) != null)
            throw new Exception("Accepted unsigned portable agy via duplicate PATH entry");
        if (WindowsCliPlatform.FindAntigravity(app, [], [fallback]) != onPath)
            throw new Exception("Invalid portable agy shadowed the installed CLI");
        File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), neighbor, true);
        if (WindowsCliPlatform.FindAntigravity(app, [], []) != null)
            throw new Exception("Accepted unrelated publisher as portable agy");
        Console.WriteLine("PASS Windows agy discovery prioritizes installed CLI, rejects unsigned or unrelated neighbors");

        // Optional signed fixture. Only inspect the signature, never run the supplied CLI.
        if (Environment.GetEnvironmentVariable("TEST_SIGNED_AGY_DIRECTORY") is { Length: > 0 } signed)
        {
            string expected = Path.Combine(signed, "agy.exe");
            var host = WindowsCliPlatform.HostDirectory(Path.Combine(signed, "AIDeck.exe"), extracted);
            if (WindowsCliPlatform.FindAntigravity(host, [], [fallback]) != expected ||
                WindowsCliPlatform.FindAntigravity(signed, [], []) != expected ||
                WindowsCliPlatform.FindAntigravity(app, [], []) != null)
                throw new Exception("Failed to distinguish a signed portable agy from a different executable");
            Console.WriteLine("PASS Windows Google-signed portable agy precedes PATH and trust stays file-specific");
        }
    }

    private static void CheckBackground(ProcessStartInfo start)
    {
        if (start.UseShellExecute || !start.CreateNoWindow || !start.RedirectStandardOutput ||
            !start.RedirectStandardError || start.Arguments.Length != 0)
            throw new Exception("Background CLI must use argument lists and redirected output");
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }
}
