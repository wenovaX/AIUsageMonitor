using System.Diagnostics;
using System.Text;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.PlatformImplementations;

namespace AIUsageMonitor.Services;

// Background commands run in a private directory with redirected I/O.
// Interactive launches share only the profile environment and authentication policy.
internal enum CodexCommand { Login, Logout, AppServer }
internal enum AgyCommand { Version, Login, Status, Usage, Credits, Models, Conversations }

internal static class CliProcess
{
    private static ProcessStartInfo Background(string executable, string? home)
    {
        if (!Path.IsPathFullyQualified(executable) || (home != null && !Path.IsPathFullyQualified(home)))
            throw new ArgumentException("CLI paths must be absolute.");
        return new(executable)
        {
            WorkingDirectory = home ?? Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
    }

    private static void SetTemp(ProcessStartInfo start, string home)
    {
        StorageLocation.RequireActiveStore();
        var path = Path.Combine(home, "tmp");
        if (new DirectoryInfo(path).LinkTarget != null) throw new IOException("Unexpected CLI temporary directory link.");
        var temp = Directory.CreateDirectory(path).FullName;
        start.Environment["TEMP"] = start.Environment["TMP"] = start.Environment["TMPDIR"] = temp;
    }

    internal static ProcessStartInfo Codex(ICliPlatform platform, string executable, string home, CodexCommand command)
    {
        ArgumentNullException.ThrowIfNull(home);
        var start = Background(executable, home);
        start.RedirectStandardInput = true;
        start.StandardInputEncoding = new UTF8Encoding(false);
        start.StandardOutputEncoding = start.StandardErrorEncoding = Encoding.UTF8;
        switch (command)
        {
            case CodexCommand.Login: start.ArgumentList.Add("login"); break;
            case CodexCommand.Logout: start.ArgumentList.Add("logout"); break;
            case CodexCommand.AppServer:
                start.ArgumentList.Add("app-server");
                start.ArgumentList.Add("--listen");
                start.ArgumentList.Add("stdio://");
                break;
            default: throw new ArgumentOutOfRangeException(nameof(command));
        }
        ConfigureCodex(platform, start, home);
        return start;
    }

    private static void ConfigureCodex(ICliPlatform platform, ProcessStartInfo start, string home)
    {
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("cli_auth_credentials_store=file");
        platform.ConfigureProcess(CliTool.Codex, start, home);
        SetTemp(start, home);
        start.Environment["CODEX_HOME"] = start.Environment["CODEX_SQLITE_HOME"] = home;
        start.Environment.Remove("CODEX_API_KEY");
        start.Environment.Remove("OPENAI_API_KEY");
        start.Environment.Remove("CODEX_ACCESS_TOKEN");
    }

    internal static void IsolateContext(ProcessStartInfo start)
    {
        foreach (var name in new[]
        {
            "CODEX_THREAD_ID", "CODEX_SHELL", "CODEX_INTERNAL_ORIGINATOR_OVERRIDE", "CODEX_REMOTE",
            "CODEX_REMOTE_TOKEN", "CODEX_AUTH_TOKEN", "AIDECK_OPENAI_API_KEY", "OPENAI_BASE_URL",
            "OPENAI_API_BASE", "NODE_OPTIONS"
        }) start.Environment.Remove(name);
    }

    internal static ProcessStartInfo Antigravity(ICliPlatform platform, string executable, string? home, AgyCommand command)
    {
        // A missing profile must never implicitly select the user's personal agy login.
        if (command != AgyCommand.Version && !platform.AllowsSharedAgyLogin)
            ArgumentNullException.ThrowIfNull(home);
        var start = Background(executable, home);
        switch (command)
        {
            case AgyCommand.Version: start.ArgumentList.Add("--version"); break;
            case AgyCommand.Models:
            case AgyCommand.Conversations:
                ArgumentNullException.ThrowIfNull(home);
                start.ArgumentList.Add(command == AgyCommand.Models ? "models" : "conversations");
                start.RedirectStandardInput = true;
                start.Environment["NO_COLOR"] = "1";
                break;
            case AgyCommand.Login:
                ArgumentNullException.ThrowIfNull(home);
                start.ArgumentList.Add("login");
                break;
            case AgyCommand.Status:
                start.ArgumentList.Add("login");
                start.ArgumentList.Add("--status");
                break;
            case AgyCommand.Usage:
                start.ArgumentList.Add("usage");
                start.ArgumentList.Add("--json");
                break;
            case AgyCommand.Credits:
                // Fixed built-in command only. Never pass account or project input to print mode.
                start.ArgumentList.Add("--no-server");
                start.ArgumentList.Add("--print");
                start.ArgumentList.Add("/credits");
                start.ArgumentList.Add("--output-format");
                start.ArgumentList.Add("json");
                start.RedirectStandardInput = true;
                break;
            default: throw new ArgumentOutOfRangeException(nameof(command));
        }
        ConfigureAgy(platform, start, home);
        return start;
    }

    private static void ConfigureAgy(ICliPlatform platform, ProcessStartInfo start, string? home)
    {
        platform.ConfigureProcess(CliTool.Antigravity, start, home);
        start.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        start.Environment.Remove("GEMINI_API_KEY");
        start.Environment.Remove("GOOGLE_API_KEY");
        start.Environment.Remove("AGY_ADC_AUTH");
        if (home == null) return;

        if (!Directory.Exists(home)) throw new DirectoryNotFoundException();
        if (new DirectoryInfo(home).LinkTarget != null) throw new IOException("Unexpected agy home link.");
        SetTemp(start, home);
        start.Environment["HOME"] = home;
        start.Environment["AGY_CLI_FORCE_FILE_TOKEN_STORAGE"] = "1";
        start.Environment["XDG_CONFIG_HOME"] = Path.Combine(home, ".config");
        start.Environment["XDG_DATA_HOME"] = Path.Combine(home, ".local", "share");
        start.Environment["XDG_CACHE_HOME"] = Path.Combine(home, ".cache");
        start.Environment.Remove("GOOGLE_APPLICATION_CREDENTIALS");
    }

#if WINDOWS_PROJECTS
    // The caller verifies project access, the account identity and the terminal
    // lock. Only absolute paths are accepted here; never interpolate shell input.
    internal static ProcessStartInfo Terminal(AiProvider provider, string executable, string home, string[] project,
        TerminalLaunchOptions? options = null)
    {
        if (!Path.IsPathFullyQualified(executable) || !Path.IsPathFullyQualified(home) ||
            project is not { Length: > 0 and <= TerminalProjects.MaxFolders } ||
            project.Any(folder => !Path.IsPathFullyQualified(folder) || folder.Any(char.IsControl)))
            throw new ArgumentException("Invalid terminal paths.");
        if (!Directory.Exists(home) || new DirectoryInfo(home).LinkTarget != null)
            throw new IOException("Unavailable terminal profile.");

        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = project[0] };
        start.Environment.Remove("CODEX_THREAD_ID");
        start.Environment.Remove("CODEX_SHELL");
        switch (provider)
        {
            case AiProvider.Codex:
                start.ArgumentList.Add("--no-daemon");
                ConfigureCodex(CliPlatform.Current, start, home);
                if (options?.WithContext == true) IsolateContext(start);
                break;
            case AiProvider.Antigravity:
                start.ArgumentList.Add("--no-server");
                ConfigureAgy(CliPlatform.Current, start, home);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(provider));
        }
        for (int i = 1; i < project.Length; i++)
        {
            start.ArgumentList.Add("--add-dir");
            start.ArgumentList.Add(project[i]);
        }
        options?.AppendTo(start, provider);
        return start;
    }
#endif
}
