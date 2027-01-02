using AIUsageMonitor.Models;
using AIUsageMonitor.Services;

internal static class CodexReloginTests
{
    internal static async Task RunAsync(CodexCliService cli)
    {
        var tokens = new TokenStorageService();
        var google = new AccountManagerService(tokens);
        var codex = new CodexAccountManagerService(tokens);
        var projects = new ApiProjectUsageService();
        var files = new AccountFileService(google, codex);
        var actions = new AccountActions(google, codex, cli, tokens, new(), files, projects);
        var providers = new AccountActionTests.TestProviders();
        var session = new RefreshSession(new(google.Accounts, codex.Accounts, projects.Accounts), new(), providers, 1);
        await session.StartAsync(() => Task.CompletedTask, providers);
        Task<AccountResult?> SignIn(CodexAccount? target) =>
            actions.ConnectCodexAsync(session.Operations.TryBegin()!, target, false);

        var old = Guid.NewGuid();
        var imported = new CodexAccount
        {
            name = "Saved name", email = "test@example.invalid", login_method = "cli",
            plan_type = "free", CliProfileId = old
        };
        var backup = AppDataPaths.GetDataFilePath("backup.json");
        var rows = AppDataPaths.GetDataFilePath("codex_accounts.json");
        Directory.CreateDirectory(AppDataPaths.DataDirectory);
        JsonFileUtility.Write(backup, new[] { imported });
        await files.ImportAsync(AiProvider.Codex, backup);
        var row = codex.Accounts.Single();
        var oldHome = LocalAppData.ProfileDirectory(old);
        if ((await SignIn(null))?.ErrorKey != "errors.codex_cli_select_card" || row.CliProfileId != old ||
            Directory.Exists(oldHome))
            throw new Exception("Add silently replaced an imported profile");
        if ((await SignIn(row))?.Account != row || row.CliProfileId is not Guid profile ||
            profile == old || Directory.Exists(oldHome) || row.id != imported.id || row.name != imported.name ||
            row.SubscriptionUntil == null || row.plan_type != "plus")
            throw new Exception("Explicit recovery did not preserve the imported card");

        var home = LocalAppData.ProfileDirectory(profile);
        var auth = Path.Combine(home, "auth.json");
        var history = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "sessions")).FullName, "fixture.jsonl");
        File.WriteAllText(history, "original");
        string previous = AccountActionTests.Login(row.email, plan: "free");
        File.WriteAllText(auth, previous);
        var saved = File.ReadAllBytes(rows);
        using var cancellation = new CancellationTokenSource();
        try
        {
            // Cancel after the credentials were swapped and the temporary file written.
            await cli.LoginAndSaveAsync(row.email, (candidate, identity) =>
                cli.ReauthenticateAsync(profile, candidate, identity.Email, () =>
                    codex.SaveCliLoginAsync(row, profile, "free", cancellation.Token, cancellation.Cancel),
                    cancellation.Token), cancellation.Token);
            throw new Exception("Canceled save succeeded");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        if (File.ReadAllText(auth) != previous || !File.ReadAllBytes(rows).SequenceEqual(saved) ||
            row.plan_type != "plus" || row.CliProfileId != profile || File.ReadAllText(history) != "original" ||
            Directory.EnumerateFiles(AppDataPaths.DataDirectory, "*.tmp").Any())
            throw new Exception("Canceled login changed credentials, account or sessions");
        Console.WriteLine("PASS cancellation before commit restores auth and removes the staged write");

        File.Delete(auth);
        var duplicate = new CodexAccount { email = row.email };
        codex.Accounts.Add(duplicate);
        if ((await SignIn(row))?.ErrorKey != "errors.codex_cli_unverified" || row.CliProfileId != profile)
            throw new Exception("Ambiguous recovery silently selected a workspace");
        codex.Accounts.Remove(duplicate);
        if ((await SignIn(row))?.Account != row || row.CliProfileId is not Guid recovered || recovered == profile ||
            !File.Exists(Path.Combine(LocalAppData.ProfileDirectory(recovered), "auth.json")) ||
            Directory.Exists(Path.Combine(LocalAppData.ProfileDirectory(recovered), "sessions")) ||
            File.Exists(auth) || File.ReadAllText(history) != "original")
            throw new Exception("Recovery adopted or deleted an unverified conversation");
        var reopened = new CodexAccountManagerService(tokens);
        await reopened.LoadAccountsAsync();
        var current = reopened.Accounts.Single();
        if (current.CliProfileId != recovered || current.id != imported.id ||
            current.name != imported.name || current.SubscriptionUntil == null)
            throw new Exception("Recovered card did not survive restart");
        Console.WriteLine("PASS imported Codex profile recovery, history isolation and restart");
    }
}
