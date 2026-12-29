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
        public Lazy<Task<string?>>? BatchLogin((AiProvider, IRefreshableAccount)[] accounts) => null;
        public RefreshRequest Create(RefreshKey key, IRefreshableAccount account, Action<RefreshPhase, Exception?> update,
            Lazy<Task<string?>>? batchLogin, bool reuseServer) { Requests++; throw new NotSupportedException(); }
        public void Start(Action<bool> changed) { }
        public void Check() { }
        public void Stop() { }
    }

    internal static async Task RunAsync(CodexCliService cli)
    {
        var tokens = new TokenStorageService();
        var google = new AccountManagerService(tokens);
        var codex = new CodexAccountManagerService(tokens);
        var projects = new ApiProjectUsageService();
        var radar = new GoogleRadarService();
        var actions = new AccountActions(google, codex, cli, tokens, radar, new(google, codex), projects);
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
        var deletion = await actions.RemoveAsync(ops.TryBegin()!, b.Provider, b, (_, _) => removed = true);
        if (deletion?.ErrorKey != "api_projects.save_error" || removed || !projects.Accounts.SequenceEqual([a,b,c]))
            throw new Exception("API save failure lost order or alias");
        try { await projects.CommitAsync(a, "replacement"); throw new Exception("Ignored failed API replacement"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (a.ProtectedCredential != "") throw new Exception("Published uncommitted credential");
        Directory.Delete(blocked);
        deletion = await actions.RemoveAsync(ops.TryBegin()!, b.Provider, b, (_, _) => removed = true);
        var records = JsonFileUtility.Read<ApiProjectAccount[]>(blocked)!;
        if (deletion is not { ErrorKey: null } || !removed || !records.Select(x => x.id).SequenceEqual([a.id,c.id]))
            throw new Exception("API retry changed neighboring accounts");

        var reservation = ops.TryBegin()!;
        if (ops.TryBegin() != null) throw new Exception("Conflicting prompt accepted");
        var replacement = new CloudAccount { id = target.id };
        google.Accounts[0] = replacement;
        var stale = await actions.RemoveAsync(reservation, AiProvider.Antigravity, target, (_, _) => { });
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
        var pending = ops.TryBegin()!;
        await session.StopAsync(() => Task.CompletedTask, () => Task.CompletedTask);
        if (pending.Ready || ops.TryBegin() != null ||
            await actions.RemoveAsync(pending, AiProvider.Codex, account, (_, _) => { }) != null ||
            codex.Accounts.Single() != account)
            throw new Exception("Accepted confirmation after shutdown");
        await ObservedProviderTests.RunAsync(actions);
        Console.WriteLine("PASS Google mismatch, stale prompts, import, API order and alias rollback");
        Console.WriteLine("PASS account operations, duplicate login, save rollback and profile replacement");
    }
}

namespace AIUsageMonitor.Services
{
    internal sealed class GoogleRadarService
    {
        internal Task<TokenResponse> AuthorizeAsync(CancellationToken token) => Task.FromResult(new TokenResponse());
        internal Task<UserInfo> GetUserInfoAsync(string access, CancellationToken token) =>
            Task.FromResult(new UserInfo { email = "other@example.invalid" });
    }
}
