using System.Text.Json;
using AIUsageMonitor.Services;

static string? Env(string name) => Environment.GetEnvironmentVariable(name);

// The test executable also serves as the child CLI.
#if WINDOWS_PROJECTS
if (args is ["login"] or ["login", "--status"])
{
    var home = Directory.GetCurrentDirectory();
    var user = Env("TEST_AGY_LINK_EMAIL");
    if (user == null || Env("HOME") != home || Env("USERPROFILE") != home ||
        Directory.GetParent(home)?.Parent?.FullName != Env("TEST_AGY_LINK_ROOT"))
        Environment.Exit(2);
    var file = AntigravityProfiles.TerminalLogin(home);
    if (args.Length == 1)
    {
        Directory.CreateDirectory(file.DirectoryName!);
        File.WriteAllText(file.FullName, user);
    }
    else if (file.Exists) Console.WriteLine($"Signed in as {File.ReadAllText(file.FullName)} (Google OAuth).");
    else Environment.Exit(1);
    return;
}
#endif
if (args.Length > 0)
{
    if (args is not (["login" or "logout", "-c", "cli_auth_credentials_store=file"] or
        ["app-server", "--listen", "stdio://", "-c", "cli_auth_credentials_store=file"]))
        Environment.Exit(3);
    var home = Directory.GetCurrentDirectory();
    var temp = Path.Combine(home, "tmp");
    if (Path.GetDirectoryName(home) != Env("TEST_CODEX_PROFILES") ||
        Env("CODEX_HOME") != home || Env("CODEX_SQLITE_HOME") != home ||
        Env("TEMP") != temp || Env("TMP") != temp || Env("TMPDIR") != temp || !Directory.Exists(temp) ||
        Env("OPENAI_API_KEY") != null || Env("CODEX_API_KEY") != null || Env("CODEX_ACCESS_TOKEN") != null)
        Environment.Exit(2);
    if (args[0] is "login" or "logout")
    {
        if (args[0] == "login" && File.Exists("callback-error"))
        {
            if (File.ReadAllText("callback-error") == "saved")
            {
                File.WriteAllText("state", "login");
                File.WriteAllText("auth.json", "{}");
            }
            Environment.Exit(1);
        }
        if (args[0] == "login")
        {
            string email = Env("TEST_CODEX_EMAIL") ?? "test@example.invalid";
            File.WriteAllText("identity", email);
            File.WriteAllText("auth.json", AccountActionTests.Login(email));
        }
        File.WriteAllText("state", args[0]);
        return;
    }
    File.AppendAllText("starts", Environment.ProcessId + Environment.NewLine);
    while (Console.ReadLine() is { } line)
    {
        using var json = JsonDocument.Parse(line);
        var request = json.RootElement;
        if (!request.TryGetProperty("id", out var id)) continue;
        var state = File.ReadAllText("state");
        if (state == "hang") await Task.Delay(30000);
        object result = request.GetProperty("method").GetString() switch
        {
            "initialize" => new { },
#if MAC_PERSONAL || WINDOWS_PROJECTS
            "model/list" => CodexModelTests.Reply(request.GetProperty("params")),
            "thread/list" or "thread/read" or "thread/archive" => CodexConversationTests.Reply(request),
#endif
            "account/read" when state == "login" => new { account = new { type = "chatgpt", email = File.ReadAllText("identity"), planType = "plus" } },
            "account/read" => new { account = (object?)null },
            "account/rateLimits/read" => new { rateLimits = new {
                primary = new { usedPercent = 27, windowDurationMins = 300, resetsAt = 1900000000 },
                secondary = new { usedPercent = 55, windowDurationMins = 10080 } } },
            _ => throw new Exception("Unexpected request")
        };
        Console.WriteLine(JsonSerializer.Serialize(new { id, result }));
    }
    return;
}

var root = AppDataPaths.DataDirectory;
var cli = new CodexCliService(Environment.ProcessPath!);
string[] inherited = ["CODEX_HOME", "CODEX_SQLITE_HOME", "OPENAI_API_KEY", "CODEX_API_KEY", "CODEX_ACCESS_TOKEN"];
var original = inherited.Concat(["TEST_CODEX_PROFILES", "TEST_CODEX_EMAIL"]).ToDictionary(key => key, Env);
try
{
    CliPlatformTests.Run(root);
    RefreshPreviewTests.Run();
    await ProjectCatalogTests.RunAsync();
#if MAC_PERSONAL
    await ProjectMigrationTests.RunAsync();
#endif
    foreach (var key in inherited) Environment.SetEnvironmentVariable(key, "test-parent");
    Environment.SetEnvironmentVariable("TEST_CODEX_PROFILES", Path.Combine(root, "codex-profiles"));
    Environment.SetEnvironmentVariable("TEST_CODEX_EMAIL", null);
    var parent = inherited.Concat(["TEMP", "TMP", "TMPDIR"]).ToDictionary(key => key, Env);
    var workingDirectory = Directory.GetCurrentDirectory();
    var first = Guid.NewGuid();
    var second = Guid.NewGuid();
    var identity = await cli.LoginAsync(first, default);
    const string secondEmail = "other@example.invalid";
    Environment.SetEnvironmentVariable("TEST_CODEX_EMAIL", secondEmail);
    var secondIdentity = await cli.LoginAsync(second, default);
    Environment.SetEnvironmentVariable("TEST_CODEX_EMAIL", null);
    if (identity.Email != "test@example.invalid" || secondIdentity.Email != secondEmail)
        throw new Exception("Login identities crossed profiles");
    var failure = Path.Combine(LocalAppData.ProfileDirectory(first), "callback-error");
    File.WriteAllText(failure, "saved");
    if (await cli.LoginAsync(first, default) != identity) throw new Exception("Did not recover saved login");
    File.WriteAllText(failure, "unchanged");
    try { await cli.LoginAsync(first, default); throw new Exception("Accepted stale login"); }
    catch (InvalidOperationException) { }
    File.Delete(failure);
    string authPath = Path.Combine(LocalAppData.ProfileDirectory(first), "auth.json");
    File.WriteAllText(authPath, "original");
#if MAC_PERSONAL || WINDOWS_PROJECTS
    await CodexModelTests.RunAsync(cli, first, identity.Email);
    await CodexConversationTests.RunAsync(cli, first, identity.Email);
#endif
    if (!OperatingSystem.IsWindows())
    {
        var redirected = Guid.NewGuid();
        var link = LocalAppData.ProfileDirectory(redirected);
        var victim = LocalAppData.ProfileDirectory(second);
        Directory.CreateSymbolicLink(link, victim);
        try
        {
            await cli.ReadUsageAsync(redirected, secondEmail);
            throw new Exception("Allowed a redirected Codex home");
        }
        catch (IOException) { }
        finally { Directory.Delete(link); }

        File.Move(authPath, authPath + ".original");
        File.CreateSymbolicLink(authPath, Path.Combine(victim, "identity"));
        try
        {
            await cli.ReadUsageAsync(first, identity.Email);
            throw new Exception("Allowed redirected Codex credentials");
        }
        catch (IOException) { }
        finally
        {
            File.Delete(authPath);
            File.Move(authPath + ".original", authPath);
        }
        Console.WriteLine("PASS redirected Codex profile and credential rejection");
    }
    var profiles = Path.GetDirectoryName(LocalAppData.ProfileDirectory(first))!;
    int originalCount = Directory.GetDirectories(profiles).Length;
    try
    {
        await cli.LoginAndSaveAsync("wrong@example.invalid", (_, _) => throw new Exception("Wrong identity committed"), default);
        throw new Exception("Wrong identity accepted");
    }
    catch (CodexCliAuthenticationException) { }
    foreach (bool cancelSave in new[] { true, false })
    {
        try
        {
            await cli.LoginAndSaveAsync(identity.Email, (candidate, _) =>
            {
                if (candidate == first) throw new Exception("Live profile used");
                if (cancelSave) throw new OperationCanceledException();
                throw new IOException();
            }, default);
            throw new Exception("Failed save succeeded");
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
    }
    if (File.ReadAllText(authPath) != "original" || Directory.GetDirectories(profiles).Length != originalCount)
        throw new Exception("Failed login affected existing credentials or left an uncommitted profile");
    Guid adopted = default;
    await cli.LoginAndSaveAsync(identity.Email, (candidate, _) => { adopted = candidate; return Task.CompletedTask; }, default);
    if (adopted == first || File.ReadAllText(authPath) != "original") throw new Exception("Profile isolation failed");
    await cli.ReadUsageAsync(adopted, identity.Email);
    await cli.DeleteLocalProfileAsync(adopted);
    Console.WriteLine("PASS staged login, wrong identity, cancellation, failed save and adoption");
    var future = DateTimeOffset.UtcNow.AddDays(6);
    void SaveClaims(DateTimeOffset? until, string accountId = "one", string plan = "plus")
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["email"] = identity.Email,
            ["https://api.openai.com/auth"] = new
            {
                chatgpt_account_id = accountId, chatgpt_plan_type = plan,
                chatgpt_subscription_active_until = until
            }
        });
        string jwt = $"header.{System.Buffers.Text.Base64Url.EncodeToString(payload)}.signature";
        File.WriteAllText(authPath, JsonSerializer.Serialize(new { tokens = new { account_id = "one", id_token = jwt } }));
    }
    Task<DateTimeOffset?> ReadDate() => CodexCliService.ReadSubscriptionUntilAsync(first, identity.Email, "plus");
    foreach (var invalid in new[] { "{}", "{", """{"tokens":{"account_id":"one","id_token":"x.%.z"}}""" })
    {
        File.WriteAllText(authPath, invalid);
        if (await ReadDate() != null) throw new Exception("Invalid profile produced a date");
    }
    SaveClaims(null);
    if (await ReadDate() != null) throw new Exception("Missing date");
    SaveClaims(future.AddDays(-7));
    if (await ReadDate() != null) throw new Exception("Past date");
    SaveClaims(future, "other");
    if (await ReadDate() != null) throw new Exception("Wrong workspace");
    SaveClaims(future, plan: "pro_lite");
    foreach (var alias in new[] { "prolite", "Pro Lite", "pro-lite" })
        if (await CodexCliService.ReadSubscriptionUntilAsync(first, identity.Email, alias) != future)
            throw new Exception("Equivalent plan spelling lost the subscription date");
    foreach (var mismatch in new[] { "pro", "pro_max", "pro100", "free" })
        if (await CodexCliService.ReadSubscriptionUntilAsync(first, identity.Email, mismatch) != null)
            throw new Exception("A different plan inherited the subscription date");
    SaveClaims(future);
    if (await CodexCliService.ReadSubscriptionUntilAsync(first, "other@example.invalid", "plus") != null ||
        await CodexCliService.ReadSubscriptionUntilAsync(first, identity.Email, "pro") != null)
        throw new Exception("Mismatched identity or plan");
    var usage = await cli.ReadUsageAsync(first, identity.Email);
    if (usage.SubscriptionUntil != future) throw new Exception("Missing active subscription date");
    if (usage.RateLimit?.PrimaryWindow is not { UsedPercent: 27, LimitWindowSeconds: 18000, ResetAt: 1900000000 }
        || usage.RateLimit.SecondaryWindow is not { UsedPercent: 55, LimitWindowSeconds: 604800 })
        throw new Exception("Invalid usage");
    await CodexUsageTests.RunAsync(cli, first, identity.Email);
    string Starts(Guid key) => Path.Combine(LocalAppData.ProfileDirectory(key), "starts");
    int Count(Guid key) => File.ReadAllLines(Starts(key)).Length;
    Task Read(Guid key) => cli.ReadUsageAsync(key, key == second ? secondEmail : identity.Email, reuseServer: true);
    bool Alive(Guid key)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(int.Parse(File.ReadAllLines(Starts(key))[^1]));
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
    }

    File.WriteAllText(Path.Combine(LocalAppData.ProfileDirectory(second), "auth.json"), "{}");
    int initial = Count(first);
    await Read(first);
    await Read(first);
    if (Count(first) != initial + 1 || !Alive(first)) throw new Exception("Server not reused");
    int other = Count(second);
    await Read(second);
    if (Count(second) != other + 1 || Alive(second)) throw new Exception("Wrong profile or two idle servers");
    await cli.SetReuseEnabledAsync(false);
    if (Alive(first)) throw new Exception("Hidden idle server");
    await Read(first);
    if (Alive(first)) throw new Exception("Hidden read retained a server");
    await cli.SetReuseEnabledAsync(true);
    await Read(first);
    await cli.ReadUsageAsync(first, identity.Email);
    if (Alive(first)) throw new Exception("Automatic refresh retained a server");
    await Read(first);
    var stamp = Path.Combine(LocalAppData.ProfileDirectory(first), "auth.json");
    File.SetLastWriteTimeUtc(stamp, DateTime.UtcNow.AddMinutes(-1));
    var oldCount = Count(first);
    await Read(first);
    if (Count(first) != oldCount + 1) throw new Exception("Reused replaced credentials");
    await Task.Delay(TimeSpan.FromSeconds(10.5));
    if (Alive(first)) throw new Exception("Idle lease did not expire");
    await Read(first);
    try { await cli.ReadUsageAsync(first, "other@example.invalid", reuseServer: true); throw new Exception("Accepted wrong account"); }
    catch (CodexCliAuthenticationException) { }
    if (Alive(first)) throw new Exception("Retained mismatched identity");
    await Read(first);
    await cli.LogoutAsync(first);
    if (Alive(first)) throw new Exception("Logout left running server");
    try { await cli.ReadUsageAsync(first, identity.Email); throw new Exception("Accepted signed-out account"); }
    catch (CodexCliAuthenticationException) { }
    await cli.ReadUsageAsync(second, secondEmail);
    File.WriteAllText(Path.Combine(root, "codex-profiles", first.ToString("N"), "state"), "hang");
    using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
    try { await cli.ReadUsageAsync(first, identity.Email, cancel.Token); throw new Exception("Ignored cancellation"); }
    catch (OperationCanceledException) { }
    await cli.LoginAsync(first, default);
    var neighbor = Path.Combine(root, "outside");
    Directory.CreateDirectory(neighbor);
    if (!OperatingSystem.IsWindows())
        Directory.CreateSymbolicLink(Path.Combine(LocalAppData.ProfileDirectory(first), "link"), neighbor);
    await Read(first);
    using var cached = System.Diagnostics.Process.GetProcessById(int.Parse(File.ReadAllLines(Starts(first))[^1]));
    await cli.DeleteLocalProfileAsync(first);
    if (!cached.HasExited) throw new Exception("Profile removed before process exit");
    if (Directory.Exists(LocalAppData.ProfileDirectory(first)) || !Directory.Exists(neighbor))
        throw new Exception("Incorrect profile cleanup");
    await cli.ReadUsageAsync(second, secondEmail);
    if (Directory.GetCurrentDirectory() != workingDirectory || parent.Any(pair => Env(pair.Key) != pair.Value))
        throw new Exception("CLI launch mutated the parent environment");
    Console.WriteLine("PASS Codex login, app-server and logout arguments, profile environment and parent isolation");
    await ResetTestDataAsync();
    if (Directory.Exists(root)) throw new Exception("Reset left data behind");
    await AccountActionTests.RunAsync(cli);
    await ResetTestDataAsync();
    await CodexReloginTests.RunAsync(cli);
    await ResetTestDataAsync();
    await AccountFileTests.RunAsync();
    await ResetTestDataAsync();
    await AccountRecoveryTests.RunAsync();
    await ResetTestDataAsync();
    await AgyDisplayTests.RunAsync();
    Console.WriteLine("PASS cleanup, reset, login, usage, identity, logout, isolation, cancellation and retry");
}
finally
{
    foreach (var (key, value) in original) Environment.SetEnvironmentVariable(key, value);
    await cli.SetReuseEnabledAsync(false);
    await ResetTestDataAsync();
}

static async Task ResetTestDataAsync()
{
    // Windows may still hold the child working directory after process exit.
    for (int attempt = 0; ; attempt++)
    {
        try { LocalAppData.Reset(); return; }
        catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 32 && attempt < 8)
        {
            await Task.Delay(50);
        }
    }
}

namespace AIUsageMonitor.Services
{
    internal static class FileSystem { internal static string AppDataDirectory => AppContext.BaseDirectory; }
    internal static class AppDataPaths
    {
        internal static string UserDataDirectory { get; } = Path.Combine(AppContext.BaseDirectory, $"test &'$; {Guid.NewGuid():N}");
        internal static string DataDirectory => Path.Combine(UserDataDirectory, "data");
        internal static string GetDataFilePath(string file, string? previous = null) => Path.Combine(DataDirectory, file);
    }
}
