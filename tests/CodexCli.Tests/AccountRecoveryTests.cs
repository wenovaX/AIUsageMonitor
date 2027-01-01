using AIUsageMonitor.Services;

internal static class AccountRecoveryTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static async Task Reject(Func<Task> write)
    {
        try { await write(); }
        catch (InvalidDataException) { return; }
        throw new Exception("An unsafe account write succeeded.");
    }

    internal static async Task RunAsync()
    {
        Directory.CreateDirectory(AppDataPaths.DataDirectory);
        var g = AppDataPaths.GetDataFilePath("accounts.json");
        var c = AppDataPaths.GetDataFilePath("codex_accounts.json");
        var tokens = AppDataPaths.GetDataFilePath("tokens.json");
        var backup = AppDataPaths.GetDataFilePath("input.json");
        var googleId = Guid.NewGuid();
        var workspace = Guid.NewGuid();
        var profile = Guid.NewGuid();
        var googleJson = $$"""[{"id":"{{googleId:D}}","email":"one@example.invalid"}]""";
        var cli = $$"""{"id":"cli","email":"two@example.invalid","CliProfileId":"{{profile}}","account_id":"{{workspace:D}}"}""";
        var codexJson = $$"""[{{cli}},{"id":"legacy","email":"three@example.invalid"}]""";
        var vault = new TokenStorageService();
        await vault.SaveTokensAsync(googleId.ToString(), "google-fixture", null);
        await vault.SaveTokensAsync("legacy", "codex-fixture", null);
        var original = File.ReadAllText(tokens);

        async Task<(AccountManagerService Google, CodexAccountManagerService Codex, AccountFileService Files)> Start()
        {
            var store = new TokenStorageService();
            var google = new AccountManagerService(store);
            var codex = new CodexAccountManagerService(store);
            var startup = AccountFileData.ReadStartupAsync();
            await Task.WhenAll(google.LoadAccountsAsync(startup), codex.LoadAccountsAsync(startup));
            return (google, codex, new(google, codex));
        }

        async Task Restored()
        {
            File.WriteAllText(g, googleJson);
            File.WriteAllText(c, codexJson);
            var (google, codex, _) = await Start();
            Check(google.Accounts.Single() is { access_token: "google-fixture", HasCredentialConflict: false } &&
                codex.Accounts.Single(x => x.id == "legacy").access_token == "codex-fixture" &&
                codex.Accounts.Single(x => x.id == "cli").CliProfileId == profile &&
                new AccountDirectory(google.Accounts, codex.Accounts).RefreshBatch(null).Length == 3,
                "A repaired file did not restore the original independent logins.");
            Check(File.ReadAllText(tokens) == original, "Recovery changed the vault.");
        }

        File.WriteAllText(g, googleJson);
        Check((await Start()).Google.Accounts.Single().HasGoogleLogin, "Missing file treated as damaged.");
        await Restored();
        foreach (var format in new[] { "N", "B", "D" })
        {
            var (_, _, files) = await Start();
            var collision = cli.Replace(workspace.ToString(), googleId.ToString(format).ToUpperInvariant())
                .Replace("two@", "new@").Replace("\"cli\"", "\"new\"").Replace(profile.ToString(), Guid.NewGuid().ToString());
            File.WriteAllText(backup, $$"""[{"id":"extra","refresh_token":"never-save"},{{collision}}]""");
            await Reject(() => files.ImportAsync(AiProvider.Codex, backup));
            Check(File.ReadAllText(c) == codexJson && File.ReadAllText(tokens) == original, "CLI import partially committed.");
        }
        Console.WriteLine("PASS CLI backup workspace conflicts across GUID spellings are atomic");

        foreach (var broken in new[] { "[{", "{}", "[null]", "", """[{"id":123}]""", """[{"id":"\uD800"}]""" })
        {
            File.WriteAllText(g, broken);
            var (google, codex, files) = await Start();
            Check(codex.Accounts.Count == 2 && codex.Accounts.Single(a => a.id == "cli").CliProfileId == profile &&
                codex.Accounts.Single(a => a.id == "legacy") is { HasCredentialConflict: true, access_token: "" } &&
                new AccountDirectory(google.Accounts, codex.Accounts).RefreshBatch(null).Single().Account.id == "cli",
                "Google damage hid an independent CLI profile or exposed a shared login.");
            await Reject(google.SaveAccountsAsync);
            await Reject(() => files.ImportAsync(AiProvider.Codex, backup));
            Check(File.ReadAllText(g) == broken && File.ReadAllText(c) == codexJson && File.ReadAllText(tokens) == original,
                "Google damage triggered a write.");
            await Restored();

            File.WriteAllText(c, broken);
            (google, codex, files) = await Start();
            Check(google.Accounts.Single() is { HasCredentialConflict: true, HasGoogleLogin: false } &&
                new AccountDirectory(google.Accounts, codex.Accounts).RefreshBatch(null).Length == 0,
                "Codex damage hid Google or allowed unverified token use.");
            await Reject(codex.SaveAccountsAsync);
            await Reject(google.SaveAccountsAsync);
            Check(File.ReadAllText(c) == broken && File.ReadAllText(g) == googleJson && File.ReadAllText(tokens) == original,
                "Codex damage triggered a write.");
            await Restored();
        }
        Console.WriteLine("PASS missing vs damaged files, CLI isolation, blocked writes and restart after repair");

        var partial = codexJson.Replace("\"two@example.invalid\"", "123");
        File.WriteAllText(c, partial);
        var result = await Start();
        Check(result.Google.Accounts.Single().HasGoogleLogin && result.Codex.Accounts.Single().id == "legacy",
            "A damaged display field hid unrelated accounts.");
        File.WriteAllText(backup, $$"""[{"id":"{{workspace:N}}","email":"collision@example.invalid"}]""");
        await Reject(() => result.Files.ImportAsync(AiProvider.Antigravity, backup));
        await Reject(result.Codex.SaveAccountsAsync);
        Check(File.ReadAllText(c) == partial && File.ReadAllText(g) == googleJson &&
            File.ReadAllText(tokens) == original, "A hidden workspace lost ownership.");
        await Restored();
        Console.WriteLine("PASS hidden workspace IDs remain reserved across imports and restart");

        File.WriteAllBytes(c, [0x5b, 0x7b, 0x22, 0x69, 0x64, 0x22, 0x3a, 0x22, 0xff, 0x22, 0x7d, 0x5d]);
        var unreadable = await Start();
        Check(unreadable.Google.Accounts.Single().HasCredentialConflict && unreadable.Codex.Accounts.Count == 0,
            "Invalid bytes produced a replacement ID.");
        await Restored();

        // A shared Codex workspace alone is not grounds for merging its members.
        var safe = $$"""[{"id":"third","email":"other@example.invalid","account_id":"{{workspace:N}}"}]""";
        var healthy = await Start();
        File.WriteAllText(backup, safe);
        await healthy.Files.ImportAsync(AiProvider.Codex, backup);
        Check((await Start()).Codex.Accounts.Count == 3, "Members of a shared Codex workspace were merged.");
        await Restored();

        var inline = googleJson.Replace("}]", ",\"refresh_token\":\"inline-fixture\"}]");
        File.WriteAllText(g, inline);
        File.Delete(c);
        Directory.CreateDirectory(c);
        try
        {
            var unavailable = await Start();
            Check(unavailable.Google.Accounts.Single() is { HasCredentialConflict: true, HasGoogleLogin: false },
                "An inaccessible file was treated as a missing file.");
            await Reject(unavailable.Google.SaveAccountsAsync);
            Check(File.ReadAllText(g) == inline && File.ReadAllText(tokens) == original,
                "Unverified legacy credentials were migrated.");
        }
        finally { Directory.Delete(c); }
        await Restored();
        Console.WriteLine("PASS shared workspace members, I/O failure and deferred migration of inline credentials");
    }
}
