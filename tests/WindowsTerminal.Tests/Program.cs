using System.Diagnostics;
using AIUsageMonitor.Services;

if (!OperatingSystem.IsWindows())
{
    Console.WriteLine("SKIP Windows console and file sharing.");
    return 0;
}

static void Check(bool value, string message)
{
    if (!value) throw new Exception(message);
}

static async Task Reject<T>(Func<Task> run) where T : Exception
{
    try { await run(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

static string? Env(string key) => Environment.GetEnvironmentVariable(key);
if (args.Length == 0) Environment.SetEnvironmentVariable("AUM_TEST_FIXTURE", Guid.NewGuid().ToString("N"));
var executable = Environment.ProcessPath!;
var fixture = AppDataPaths.Root;
var codex = LocalAppData.ProfileDirectory(Guid.ParseExact("11111111111111111111111111111111", "N"));
var agy = Path.Combine(AppDataPaths.DataDirectory, "agy-profiles", new string('2', 32), new string('3', 32));
var project = Path.Combine(fixture, "한글 & $ ^ ' % ! (1)");
var extra = Path.Combine(fixture, "more & folders");
var ready = Path.Combine(project, "ready");
var done = Path.Combine(project, "exit");
void ExitChild(int status)
{
    File.WriteAllText(done + ".tmp", status.ToString());
    File.Move(done + ".tmp", done);
}
Task<TerminalRun> Launch(AiProvider provider, string home, Func<Task>? check = null) =>
    DesktopTerminal.StartAsync(provider, executable, home, [project, extra], false,
        check ?? (() => Task.CompletedTask), CancellationToken.None);

if (args is ["owner"])
{
    await Launch(AiProvider.Codex, codex);
    return 0; // Leave the child running, just like quitting the monitor.
}

if (args is ["login", "--status"])
{
    if (Directory.GetCurrentDirectory() != agy) return 20;
    if (Env("AUM_TEST_SIGNED_OUT") == "1")
    {
        Console.Error.WriteLine("Error: not signed in; run 'agy.exe login' to sign in");
        return 1;
    }
    Console.WriteLine("Signed in as fixture@example.invalid (Google OAuth).");
    return 0;
}

if (args.Length > 0)
{
    bool google = args[0] == "--no-server";
    string home = google ? agy : codex;
    if (Directory.GetCurrentDirectory() != project || Console.IsInputRedirected ||
        Env("TEMP") != Path.Combine(home, "tmp") || Env("OPENAI_API_KEY") != null ||
        Env("CODEX_API_KEY") != null || Env("CODEX_ACCESS_TOKEN") != null ||
        Env("GEMINI_API_KEY") != null || Env("GOOGLE_API_KEY") != null || Env("AGY_ADC_AUTH") != null ||
        Env("GOOGLE_APPLICATION_CREDENTIALS") != null || Env("GOOGLE_OAUTH_ACCESS_TOKEN") != null) return 20;
    if (google)
    {
        if (args is not ["--no-server", "--add-dir", var other] || other != extra ||
            Env("HOME") != agy || Env("USERPROFILE") != agy ||
            Env("CODEX_HOME") != null || Env("AGY_CLI_FORCE_FILE_TOKEN_STORAGE") != "1") return 21;
    }
    else if (args is not ["--no-daemon", "-c", "cli_auth_credentials_store=file", "--add-dir", var folder] ||
        folder != extra || Env("CODEX_HOME") != codex || Env("CODEX_SQLITE_HOME") != codex) return 22;

    File.WriteAllText(ready, "ready");
    for (int i = 0; i < 500 && !File.Exists(done); i++) await Task.Delay(20);
    return File.Exists(done) ? int.Parse(File.ReadAllText(done)) : 23;
}

static async Task WaitUntil(Func<bool> condition)
{
    for (int i = 0; i < 400 && !condition(); i++) await Task.Delay(20);
    Check(condition(), "Timed out waiting for the synthetic CLI");
}

static async Task CheckReauthenticationAsync()
{
    var home = Guid.NewGuid();
    var candidate = Guid.NewGuid();
    var live = Directory.CreateDirectory(LocalAppData.ProfileDirectory(home)).FullName;
    var staging = Directory.CreateDirectory(LocalAppData.ProfileDirectory(candidate)).FullName;
    var original = Path.Combine(live, "auth.json");
    var incoming = Path.Combine(staging, "auth.json");
    var history = Path.Combine(Directory.CreateDirectory(Path.Combine(live, "sessions")).FullName, "session");
    File.WriteAllText(history, "existing conversation");
    File.WriteAllText(original, "old");
    File.WriteAllText(incoming, "new");

    int saves = 0;
    Task Save()
    {
        Check(File.ReadAllText(original) == "new" && File.ReadAllText(incoming) == "old",
            "Reauthentication did not retain the original credential during save");
        return ++saves == 1 ? Task.FromException(new IOException("Simulated save failure")) : Task.CompletedTask;
    }
    await Reject<IOException>(() => TerminalProtection.ReauthenticateAsync(home, candidate, Save));
    Check(saves == 1 && File.ReadAllText(original) == "old" && File.ReadAllText(incoming) == "new" &&
        File.ReadAllText(history) == "existing conversation", "Failed save changed the original login or history");

    await TerminalProtection.ReauthenticateAsync(home, candidate, Save);
    Check(saves == 2 && File.ReadAllText(original) == "new" && File.ReadAllText(incoming) == "old" &&
        File.ReadAllText(history) == "existing conversation" && !Directory.EnumerateFiles(staging, "*.swap").Any(),
        "Successful reauthentication moved the home or left a swap file");
    Console.WriteLine("PASS Windows reauthentication rollback and successful replacement preserve the original home and history");
}

try
{
    await CheckReauthenticationAsync();
    foreach (string key in new[] { "OPENAI_API_KEY", "CODEX_API_KEY", "CODEX_ACCESS_TOKEN", "GEMINI_API_KEY", "CODEX_HOME",
        "GOOGLE_API_KEY", "AGY_ADC_AUTH", "GOOGLE_APPLICATION_CREDENTIALS", "GOOGLE_OAUTH_ACCESS_TOKEN" })
        Environment.SetEnvironmentVariable(key, "synthetic");
    Directory.CreateDirectory(project);
    Directory.CreateDirectory(extra);
    Directory.CreateDirectory(codex);
    var auth = Path.Combine(codex, "auth.json");
    File.WriteAllText(auth, "dummy");
    Directory.CreateDirectory(agy);
    File.WriteAllText(Path.Combine(Path.GetDirectoryName(agy)!, "current"), Path.GetFileName(agy));
    var google = AntigravityProfiles.TerminalLogin(agy);
    Directory.CreateDirectory(google.DirectoryName!);
    File.WriteAllText(google.FullName, "dummy");
    var profiles = new AntigravityProfiles(AppDataPaths.DataDirectory, executable);
    var accountId = new string('2', 32);
    Task<string> Verify(string email) => profiles.VerifyTerminalAsync(accountId, agy, email, default);
    Environment.SetEnvironmentVariable("AUM_TEST_SIGNED_OUT", "1");
    await Reject<AgyAuthenticationException>(() => Verify("fixture@example.invalid"));
    Environment.SetEnvironmentVariable("AUM_TEST_SIGNED_OUT", null);
    await Reject<AgyAuthenticationException>(() => Verify("other@example.invalid"));
    Check(await Verify("fixture@example.invalid") == executable, "Valid terminal identity rejected");
    Check(profiles.CheckedHome(accountId) == agy, "Valid launch home missing");
    var marker = Path.Combine(Path.GetDirectoryName(agy)!, "current");
    using (File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.None))
        await Reject<IOException>(() => Task.FromResult(profiles.CheckedHome(accountId)));
    File.WriteAllText(google.FullName, "");
    await Reject<AgyAuthenticationException>(() => Verify("fixture@example.invalid"));
    File.WriteAllText(google.FullName, "dummy");
    Console.WriteLine("PASS agy terminal login, signed-out, wrong identity and empty private profile");
    await Reject<CodexCliException>(() => Task.FromResult(DesktopTerminal.Project(fixture)));
    await Reject<CodexCliException>(() => Task.FromResult(DesktopTerminal.Project(agy)));
    await Reject<CodexCliException>(() => DesktopTerminal.StartAsync(AiProvider.Codex, executable, codex,
        [project, fixture], false, () => Task.CompletedTask, default));
    var redirect = Path.Combine(fixture, "redirect");
    try
    {
        Directory.CreateSymbolicLink(redirect, project);
        await Reject<CodexCliException>(() => Task.FromResult(DesktopTerminal.Project(redirect)));
        Console.WriteLine("PASS redirected project rejected");
    }
    catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException io && (io.HResult & 0xffff) == 1314)
    {
        Console.WriteLine("SKIP symbolic link fixture requires the Windows create-link privilege");
    }
    await Reject<CodexCliException>(() => Launch(AiProvider.Codex, agy));
    await Reject<CodexCliException>(() => Launch(AiProvider.Antigravity, codex));
    await Reject<CodexCliException>(() => Launch(AiProvider.Codex, codex, () => File.WriteAllTextAsync(auth, "changed")));
    await Reject<OperationCanceledException>(() => Launch(AiProvider.Codex, codex, () => throw new OperationCanceledException()));
    Check(!WindowsCliTerminal.IsBusy(codex) && !File.Exists(ready), "Aborted launch kept a lock or started a child");
    Console.WriteLine("PASS folder boundaries, wrong home, changed credentials and cancelled handoff");

    foreach (var (provider, home, status) in new[] {
        (AiProvider.Codex, codex, 0), (AiProvider.Antigravity, agy, 17), (AiProvider.Codex, codex, 130) })
    {
        var unrelated = Path.Combine(fixture, "not-for-child");
        TerminalRun running;
        using (File.OpenHandle(unrelated, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Inheritable))
            running = await Launch(provider, home);
        await WaitUntil(() => File.Exists(ready) || running.Failed.IsCompleted);
        Check(File.Exists(ready), "The synthetic CLI rejected the console, arguments or environment");
        using (File.OpenHandle(unrelated, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        Check(WindowsCliTerminal.IsBusy(home) && !WindowsCliTerminal.IsBusy(home == codex ? agy : codex), "Wrong lock");
        await Reject<TerminalBusyException>(() => Launch(provider, home));
        ExitChild(status);
        Check(await running.Failed.WaitAsync(TimeSpan.FromSeconds(8)) == (status == 17), "Wrong exit status");
        Check(!WindowsCliTerminal.IsBusy(home) && TerminalSessions.HasMarker(home), "Exit lost history or lease");
        File.Delete(done);
        File.Delete(ready);
    }
    Console.WriteLine("PASS native console, literal paths, isolated Codex/agy, restricted handles, busy, failure and Ctrl+C");

    using var owner = Process.Start(new ProcessStartInfo(executable, "owner") { UseShellExecute = false, CreateNoWindow = true })!;
    await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
    Check(owner.ExitCode == 0, "Monitor exit");
    await WaitUntil(() => File.Exists(ready));
    Check(WindowsCliTerminal.IsBusy(codex), "CLI lease lost when the monitor exited");
    ExitChild(0);
    await WaitUntil(() => !WindowsCliTerminal.IsBusy(codex));
    Console.WriteLine("PASS independent child retains the profile lease after monitor exit");
}
finally
{
    if (Directory.Exists(fixture)) Directory.Delete(fixture, recursive: true);
}
return 0;

namespace AIUsageMonitor.Services
{
    internal static class AppDataPaths
    {
        internal static string Root { get; } = Fixture();
        internal static string UserDataDirectory => Path.Combine(Root, "userdata");
        internal static string DataDirectory => Path.Combine(UserDataDirectory, "data");

        private static string Fixture()
        {
            var parent = new DirectoryInfo(AppContext.BaseDirectory);
            while (parent != null && parent.Name != "msbuild") parent = parent.Parent;
            if (parent?.Parent is not { Name: "temp", Parent.Name: "build" } temp) throw new InvalidOperationException();
            var id = Environment.GetEnvironmentVariable("AUM_TEST_FIXTURE");
            if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidOperationException();
            return Path.Combine(temp.FullName, "work", "windows-terminal-tests", id);
        }
    }
}
