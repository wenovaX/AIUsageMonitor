using AIUsageMonitor.Models;
using AIUsageMonitor.Services;

internal static class AccountActionTests
{
    internal sealed class TestProviders : IRefreshProviders, IRefreshNetwork
    {
        internal int Requests;
        public Task<bool> LoadAsync() => Task.FromResult(true);
        public Task StopReuseAsync() => Task.CompletedTask;
        public Task SaveAsync(AiProvider provider) => throw new NotSupportedException();
        public Func<Task<string?>>? SharedLoginProbe => null;
        public RefreshRequest Create(RefreshKey key, IRefreshableAccount account, Action<RefreshPhase, Exception?> update,
            SharedLoginBatch? batchLogin, bool reuseServer) { Requests++; throw new NotSupportedException(); }
        public void Start(Action<bool> changed) { }
        public Task CheckAsync() => Task.CompletedTask;
        public void Stop() { }
    }

    internal static async Task RunAsync(CodexCliService cli)
    {
        var tokens = new TokenStorageService();
        var google = new AccountManagerService(tokens);
        var codex = new CodexAccountManagerService(tokens);
        var projects = new ApiProjectUsageService();
        var radar = new GoogleRadarService();
        var actions = new AccountActions(google, codex, cli, tokens, radar, new(google, codex), projects)
        {
#if WINDOWS_PROJECTS
            AgyProfiles = new(AppDataPaths.DataDirectory, Environment.ProcessPath!)
#endif
        };
        var providers = new TestProviders();
        var session = new RefreshSession(new(google.Accounts, codex.Accounts, projects.Accounts), new(), providers, 1);
        var ops = session.Operations;
        await session.StartAsync(() => Task.CompletedTask, providers);
        var account = (await actions.ConnectCodexAsync(ops.TryBegin()!, null, false))?.Account as CodexAccount;
        if (account?.CliProfileId is not Guid old || codex.Accounts.Single() != account)
            throw new Exception("Missing committed profile");
        var path = AppDataPaths.GetDataFilePath("codex_accounts.json");
        var original = File.ReadAllBytes(path);
        if ((await actions.ConnectCodexAsync(ops.TryBegin()!, null, false))?.ErrorKey != "errors.codex_cli_duplicate")
            throw new Exception("Duplicate login accepted");
        File.Delete(path);
        Directory.CreateDirectory(path);
        var failed = await actions.ConnectCodexAsync(ops.TryBegin()!, account, false);
        if (failed?.ErrorKey == null || account.CliProfileId != old || !Directory.Exists(LocalAppData.ProfileDirectory(old)))
            throw new Exception("Failed write lost the live profile");
        Directory.Delete(path);
        File.WriteAllBytes(path, original);
        var retry = await actions.ConnectCodexAsync(ops.TryBegin()!, account, false);
        var persisted = JsonFileUtility.Read<List<CodexAccount>>(path)!.Single();
        if (retry?.Account != account || account.CliProfileId == old || persisted.CliProfileId != account.CliProfileId ||
            Directory.Exists(LocalAppData.ProfileDirectory(old)))
            throw new Exception("Did not commit and retire the old profile");
#if MAC_PERSONAL
        await TerminalProtectionTests.RunAsync(actions, session, codex, account, providers, path);
#endif

        var target = new CloudAccount { email = "expected@example.invalid" };
        google.Accounts.Add(target);
        var mismatch = await actions.ConnectGoogleAsync(ops.TryBegin()!, target, false);
        if (mismatch?.ErrorKey != "errors.agy_mismatch" || google.Accounts.Count != 1 || target.HasGoogleLogin)
            throw new Exception("Reauthentication accepted a different Google identity");

        var a = new ApiProjectAccount { Provider = AiProvider.OpenAiApi };
        var b = new ApiProjectAccount { Provider = AiProvider.GeminiApi };
        var c = new ApiProjectAccount { Provider = AiProvider.OpenAiApi };
        projects.Accounts.AddRange([a,b,c]);
        bool removed = false;
        var blocked = AppDataPaths.GetDataFilePath("api-projects.json");
        Directory.CreateDirectory(blocked);
        var deletion = await actions.RemoveAsync(ops.TryBegin()!, b.Provider, b, (_, _) => { removed = true; return Task.CompletedTask; });
        if (deletion?.ErrorKey != "api_projects.save_error" || removed || !projects.Accounts.SequenceEqual([a,b,c]))
            throw new Exception("API save failure lost order or alias");
        try { await projects.CommitAsync(a, "replacement"); throw new Exception("Ignored failed API replacement"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (a.ProtectedCredential != "") throw new Exception("Published uncommitted credential");
        Directory.Delete(blocked);
        deletion = await actions.RemoveAsync(ops.TryBegin()!, b.Provider, b, (_, _) => { removed = true; return Task.CompletedTask; });
        var records = JsonFileUtility.Read<ApiProjectAccount[]>(blocked)!;
        if (deletion is not { ErrorKey: null } || !removed || !records.Select(x => x.id).SequenceEqual([a.id,c.id]))
            throw new Exception("API retry changed neighboring accounts");

        var reservation = ops.TryBegin()!;
        if (ops.TryBegin() != null) throw new Exception("Conflicting prompt accepted");
        var replacement = new CloudAccount { id = target.id };
        google.Accounts[0] = replacement;
        var stale = await actions.RemoveAsync(reservation, AiProvider.Antigravity, target, (_, _) => Task.CompletedTask);
        if (stale?.ErrorKey == null || google.Accounts.Single() != replacement)
            throw new Exception("Stale removal reached the replacement account");

        var import = AppDataPaths.GetDataFilePath("sample.json");
        File.WriteAllText(import, "{");
        if ((await actions.ImportAsync(ops.TryBegin()!, AiProvider.Codex, import))?.ErrorKey == null ||
            codex.Accounts.Single() != account)
            throw new Exception("Malformed import accepted");
        File.WriteAllText(import, actions.Export(AiProvider.Codex));
        if (await actions.ImportAsync(ops.TryBegin()!, AiProvider.Codex, import) is not { ErrorKey: null } ||
            codex.Accounts.Single().CliProfileId != account.CliProfileId)
            throw new Exception("Reimport changed profile ownership");
#if WINDOWS_PROJECTS
        await CheckGoogleThenAgyAsync(actions, ops, tokens);
#endif
        var pending = ops.TryBegin()!;
        await session.StopAsync(() => Task.CompletedTask, () => Task.CompletedTask);
        if (pending.Ready || ops.TryBegin() != null ||
            await actions.RemoveAsync(pending, AiProvider.Codex, account, (_, _) => Task.CompletedTask) != null ||
            codex.Accounts.Single() != account)
            throw new Exception("Accepted confirmation after shutdown");
        await ObservedProviderTests.RunAsync(actions);
        Console.WriteLine("PASS Google mismatch, stale prompts, import, API order and alias rollback");
        Console.WriteLine("PASS account operations, duplicate login, save rollback and profile replacement");
    }
#if WINDOWS_PROJECTS
    private sealed class ProbeProviders(CloudAccount linked) : IRefreshProviders
    {
        internal int Probes;
        internal List<SharedLoginBatch?> SharedReads { get; } = [];
        public Func<Task<string?>> SharedLoginProbe => () =>
        {
            Probes++;
            return Task.FromResult<string?>(null);
        };
        public Task<bool> LoadAsync() => Task.FromResult(true);
        public Task StopReuseAsync() => Task.CompletedTask;
        public Task SaveAsync(AiProvider provider) => Task.CompletedTask;
        public RefreshRequest Create(RefreshKey key, IRefreshableAccount account, Action<RefreshPhase, Exception?> update,
            SharedLoginBatch? batchLogin, bool reuseServer) =>
            new(key, async _ =>
            {
                if (account is not CloudAccount || account == linked) return;
                SharedReads.Add(batchLogin);
                if (batchLogin != null) await batchLogin.Current.Value;
            }, 1, TimeSpan.FromSeconds(5), update);
    }

    private static async Task CheckSharedCandidatesAsync(CloudAccount linked)
    {
        List<CloudAccount> rows = [linked, new() { email = "first@example.invalid" }];
        var providers = new ProbeProviders(linked);
        var session = new RefreshSession(new(rows, [new CodexAccount()]), new(), providers, 1);
        await session.StartAsync(() => Task.CompletedTask, new TestProviders());
        try
        {
            await session.RefreshAllAsync(RefreshPriority.Manual);
            if (providers.SharedReads is not [null] || providers.Probes != 0)
                throw new Exception("Private agy or Codex counted as a shared login candidate");
            rows.Add(new() { email = "second@example.invalid" });
            await session.RefreshAllAsync(RefreshPriority.Manual);
            if (providers.SharedReads is not [null, { } first, { } second] || first != second || providers.Probes != 1)
                throw new Exception("Multiple shared agy candidates did not reuse one login probe");
            Console.WriteLine("PASS mixed private, shared and Codex batch login selection");
        }
        finally { await session.StopAsync(() => Task.CompletedTask, () => Task.CompletedTask); }
    }

    private static async Task CheckGoogleThenAgyAsync(AccountActions actions, AccountOperations ops, TokenStorageService tokens)
    {
        using var login = ops.TryBegin()!;
        var result = await actions.ConnectGoogleAsync(login, null, false);
        if (result?.Account is not CloudAccount google || ops.Busy || !google.HasGoogleLogin)
            throw new Exception("Google login not saved before the optional second step");
        var saved = await tokens.LoadTokensAsync(google.id);
        if (saved.RefreshToken != "google-fixture") throw new Exception("Missing initial Google credential");
        var root = Environment.GetEnvironmentVariable("TEST_AGY_LINK_ROOT");
        var identity = Environment.GetEnvironmentVariable("TEST_AGY_LINK_EMAIL");
        try
        {
            Environment.SetEnvironmentVariable("TEST_AGY_LINK_ROOT", Path.Combine(AppDataPaths.DataDirectory, "agy-profiles"));
            int verified = 0;
            async Task<AccountResult?> Link(string email)
            {
                Environment.SetEnvironmentVariable("TEST_AGY_LINK_EMAIL", email);
                using var request = ops.TryBegin() ?? throw new Exception("Login reservation still busy");
                var link = await actions.ConnectAgyAsync(request, google, false, _ => verified++, onlyIfUnlinked: true);
                if (await tokens.LoadTokensAsync(google.id) != saved || google.refresh_token != saved.RefreshToken)
                    throw new Exception("agy login changed Google credentials");
                return link;
            }

            if ((await Link("different@example.invalid"))?.ErrorKey != "errors.agy_mismatch" ||
                verified != 0 || google.AgyLinked || actions.AgyProfiles.IsLinked(google.id))
                throw new Exception("Wrong agy identity accepted");
            if ((await Link(google.email))?.Account != google || verified != 1 || !google.AgyLinked || !actions.AgyProfiles.IsLinked(google.id))
                throw new Exception("Matching agy profile was not linked");
            var home = actions.AgyProfiles.CurrentHome(google.id);
            if (home == null || (await Link(google.email))?.ErrorKey == null || verified != 1 ||
                actions.AgyProfiles.CurrentHome(google.id) != home || ops.Busy)
                throw new Exception("Repeated first run replaced the linked home");
            await CheckSharedCandidatesAsync(google);
            Console.WriteLine("PASS Google then agy, identity mismatch, retry, retained credentials and duplicate protection");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TEST_AGY_LINK_ROOT", root);
            Environment.SetEnvironmentVariable("TEST_AGY_LINK_EMAIL", identity);
        }
    }
#endif
}

namespace AIUsageMonitor.Services
{
    internal sealed class GoogleRadarService
    {
        internal Task<TokenResponse> AuthorizeAsync(CancellationToken token) => Task.FromResult(new TokenResponse { access_token = "test-access", refresh_token = "google-fixture" });
        internal Task<UserInfo> GetUserInfoAsync(string access, CancellationToken token) =>
            Task.FromResult(new UserInfo { email = "other@example.invalid" });
    }
}
