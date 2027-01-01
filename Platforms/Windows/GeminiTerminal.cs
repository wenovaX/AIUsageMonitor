#if WINDOWS_PROJECTS
using System.Diagnostics;
using System.Text.Json;
using AIUsageMonitor.PlatformImplementations;

namespace AIUsageMonitor.Services;

// API projects never use an OAuth profile, even when both cards are in the same group.
internal static class GeminiTerminal
{
    private static readonly ApiTerminalProfiles Profiles = new("gemini-api-profiles");
    internal static string Home(Guid accountId) => Profiles.Home(accountId);
    internal static void RequireIdle(Guid accountId) => Profiles.RequireIdle(accountId);
    internal static void Remove(Guid accountId) => Profiles.Remove(accountId);
    internal static bool AnyBusy => Profiles.AnyBusy;
    private static void ValidateHome(string home)
    {
        if (!Guid.TryParseExact(Path.GetFileName(home), "N", out var id) ||
            !string.Equals(Home(id), home, StringComparison.OrdinalIgnoreCase))
            throw new CodexCliException("errors.terminal_changed");
        var login = AntigravityProfiles.TerminalLogin(home);
        if (login.Exists || File.Exists(login.FullName + "-session"))
            throw new CodexCliException("errors.terminal_changed");
    }

    // Accept only a provider selection. Never merge user credentials, custom endpoints
    // or hooks into the file which configures this app-managed API session.
    private static FileStream LockSettings(string home)
    {
        var directory = Directory.CreateDirectory(Path.Combine(home, ".gemini", "antigravity-cli")).FullName;
        if (!WindowsCliTerminal.IsDirectDirectory(directory)) throw new InvalidDataException();
        var file = new FileInfo(Path.Combine(directory, "settings.json"));
        if (file.LinkTarget != null) throw new InvalidDataException();
        if (!file.Exists)
        {
            using var output = new FileStream(file.FullName, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write("{\"modelProvider\":\"gemini\"}"u8);
        }
        var input = file.OpenRead();
        try
        {
            if (input.Length is 0 or > 4096) throw new InvalidDataException();
            using var document = JsonDocument.Parse(input);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                !root.TryGetProperty("modelProvider", out var provider) ||
                provider.ValueKind != JsonValueKind.String || !provider.ValueEquals("gemini"))
                throw new InvalidDataException();
            return input;
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    private static string Executable()
    {
        var executable = AntigravityCliStatus.FindExecutable();
        if (executable == null || !WindowsCliTerminal.IsDirectDirectory(Path.GetDirectoryName(executable)!))
            throw new CodexCliException("errors.terminal_launch");
        return executable;
    }

    // The catalog comes from the CLI itself. The caller holds LockTrustedAgy
    // across Process.Start; this command never decrypts an account key.
    internal static ProcessStartInfo Probe(string home, AgyCommand command) =>
        CreateModelsCommand(Executable(), home, command);

    internal static ProcessStartInfo CreateModelsCommand(string executable, string home, AgyCommand command = AgyCommand.Models)
    {
        if (command is not (AgyCommand.Models or AgyCommand.Conversations)) throw new InvalidDataException();
        PrepareHome(home);
        if (WindowsCliTerminal.IsBusy(home)) throw new TerminalBusyException();
        using var settings = LockSettings(home);
        var start = CliProcess.Antigravity(CliPlatform.Current, executable, home, command);
        ApiTerminalProfiles.RestrictEnvironment(start);
        start.Environment["GEMINI_API_KEY"] = "model-catalog-only";
        return start;
    }

    internal static async Task<TerminalRun> StartAsync(string home, string[] project, bool managed,
        Func<Task> check, Func<Task<string>> readKey, TerminalLaunchOptions? options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var executable = Executable();
        using var image = WindowsCliPlatform.LockTrustedAgy(executable);
        return await StartCoreAsync(executable, home, project, managed, check, readKey, options, token);
    }

#if TERMINAL_TEST
    // The fixture is the test process itself, never a PATH entry or an installed CLI.
    internal static Task<TerminalRun> StartFixtureAsync(string home, string[] project, Func<Task> check,
        Func<Task<string>> readKey, string? model, Guid? conversation, CancellationToken token = default) =>
        StartCoreAsync(Environment.ProcessPath!, home, project, false, check, readKey, new(model, conversation), token);
#endif

    private static void PrepareHome(string home)
    {
        ValidateHome(home);
        StorageLocation.RequireActiveStore();
        Directory.CreateDirectory(home);
        if (!WindowsCliTerminal.IsDirectDirectory(home)) throw new InvalidDataException();
    }

    private static async Task<TerminalRun> StartCoreAsync(string executable, string home, string[] project,
        bool managed, Func<Task> check, Func<Task<string>> readKey, TerminalLaunchOptions? options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        TerminalProjects.Resolve(project, folder => WindowsCliTerminal.Project(folder, managed));
        PrepareHome(home);
        using var lease = WindowsCliTerminal.Reserve(home);
        await check();
        token.ThrowIfCancellationRequested();
        ValidateHome(home);
        var start = CliProcess.Terminal(AiProvider.Antigravity, executable, home, project, options);
        ApiTerminalProfiles.RestrictEnvironment(start);
        using var settings = LockSettings(home);
        string key = await readKey();
        if (!ApiProjectAccount.IsGeminiKey(key))
            throw new InvalidDataException();
        await check();
        token.ThrowIfCancellationRequested();
        ValidateHome(home);
        TerminalProjects.Resolve(project, folder => WindowsCliTerminal.Project(folder, managed));
        start.Environment["GEMINI_API_KEY"] = key;
        try { return new TerminalRun(WindowsConsole.Start(start, lease)); }
        finally { start.Environment.Remove("GEMINI_API_KEY"); }
    }
}
#endif
