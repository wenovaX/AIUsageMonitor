#if WINDOWS_PROJECTS
using System.Diagnostics;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.PlatformImplementations;

namespace AIUsageMonitor.Services;

// A provider-specific environment variable avoids a second copy of the key
// in auth.json. The subscription login and API workspace never share a home.
internal static class OpenAiTerminal
{
    private const string KeyVariable = "AIDECK_OPENAI_API_KEY";
    private static readonly ApiTerminalProfiles Profiles = new("openai-api-profiles");
    internal static string Home(Guid id) => Profiles.Home(id);
    internal static void RequireIdle(Guid id) => Profiles.RequireIdle(id);
    internal static void Remove(Guid id) => Profiles.Remove(id);
    internal static bool AnyBusy => Profiles.AnyBusy;

    private static void Validate(string home)
    {
        if (!Guid.TryParseExact(Path.GetFileName(home), "N", out var id) ||
            !string.Equals(Home(id), home, StringComparison.OrdinalIgnoreCase))
            throw new CodexCliException("errors.terminal_changed");
        foreach (var name in new[] { "auth.json", "config.toml", ".env" })
        {
            var file = new FileInfo(Path.Combine(home, name));
            if (file.LinkTarget != null || Directory.Exists(file.FullName) ||
                file.Exists && name != "config.toml")
                throw new CodexCliException("errors.terminal_changed");
        }
    }

    internal static void RequireIdle(string home)
    {
        Validate(home);
        if (WindowsCliTerminal.IsBusy(home)) throw new TerminalBusyException();
    }

    private static void Prepare(string home)
    {
        RequireIdle(home);
        StorageLocation.RequireActiveStore();
        Directory.CreateDirectory(home);
        if (!WindowsCliTerminal.IsDirectDirectory(home)) throw new InvalidDataException();
    }

    private static string Executable() => CliPlatform.Current.FindExecutable(CliTool.Codex)
        ?? throw new CodexCliException(CliPlatform.Current.CodexMissingKey);

    private static void Configure(ProcessStartInfo start)
    {
        ApiTerminalProfiles.RestrictEnvironment(start);
        // All arguments are fixed, public TOML values. Do not interpolate the key.
        void Set(string value)
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(value);
        }
        Set("model_provider='aideck_openai'");
        Set("model_providers.aideck_openai.name='OpenAI'");
        Set("model_providers.aideck_openai.base_url='https://api.openai.com/v1'");
        Set("model_providers.aideck_openai.wire_api='responses'");
        Set($"model_providers.aideck_openai.env_key='{KeyVariable}'");
        Set($"shell_environment_policy.exclude=['{KeyVariable}']");
    }

    internal static Process StartProbe(string home)
    {
        var executable = Executable();
        using var image = WindowsCliPlatform.LockTrustedCodex(executable);
        Prepare(home);
        var start = CliProcess.Codex(CliPlatform.Current, executable, home, CodexCommand.AppServer);
        Configure(start);
        start.Environment[KeyVariable] = "local-catalog-only";
        var process = Process.Start(start) ?? throw new CodexCliException("errors.codex_cli_command");
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        return process;
    }

    internal static async Task<TerminalRun> StartAsync(string home, string[] folders, bool managed,
        Func<Task> check, Func<Task<string>> readKey, TerminalLaunchOptions? options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var executable = Executable();
        using var image = WindowsCliPlatform.LockTrustedCodex(executable);
        return await StartCoreAsync(executable, home, folders, managed, check, readKey, options, token);
    }

#if TERMINAL_TEST
    internal static Task<TerminalRun> StartFixtureAsync(string home, string[] folders, Func<Task> check,
        Func<Task<string>> readKey, TerminalLaunchOptions? options, CancellationToken token = default) =>
        StartCoreAsync(Environment.ProcessPath!, home, folders, false, check, readKey, options, token);
#endif

    private static async Task<TerminalRun> StartCoreAsync(string executable, string home, string[] folders,
        bool managed, Func<Task> check, Func<Task<string>> readKey, TerminalLaunchOptions? options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        TerminalProjects.Resolve(folders, folder => WindowsCliTerminal.Project(folder, managed));
        Prepare(home);
        using var lease = WindowsCliTerminal.Reserve(home);
        await check();
        token.ThrowIfCancellationRequested();
        Validate(home);
        var start = CliProcess.Terminal(AiProvider.Codex, executable, home, folders);
        Configure(start);
        options?.AppendTo(start, AiProvider.OpenAiApi);
        var key = await readKey();
        if (!ApiProjectAccount.IsRegularOpenAiKey(key)) throw new InvalidDataException();
        await check();
        token.ThrowIfCancellationRequested();
        Validate(home);
        TerminalProjects.Resolve(folders, folder => WindowsCliTerminal.Project(folder, managed));
        start.Environment[KeyVariable] = key;
        try { return new(WindowsConsole.Start(start, lease)); }
        finally { start.Environment.Remove(KeyVariable); }
    }
}
#endif
