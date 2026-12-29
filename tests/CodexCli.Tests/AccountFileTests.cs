using AIUsageMonitor.Models;
using AIUsageMonitor.Services;

internal static class AccountFileTests
{
    internal static async Task RunAsync()
    {
        var directory = Directory.CreateDirectory(AppDataPaths.DataDirectory);
        string FileFor(string name) => Path.Combine(directory.FullName, name);
        var googlePath = FileFor("accounts.json");
        var codexPath = FileFor("codex_accounts.json");
        var vaultPath = FileFor("tokens.json");
        var input = FileFor("input.json");
        var vault = new TokenStorageService();
        var google = new AccountManagerService(vault);
        var codex = new CodexAccountManagerService(vault);
        var files = new AccountFileService(google, codex);
        const AiProvider ag = AiProvider.Antigravity;
        const AiProvider cx = AiProvider.Codex;

        const string damaged = """
            [
              {"id":"one","email":"one@example.invalid","name":null,"quotas":null,"refresh_token":"keep"},
              {"id":"two","email":"two@example.invalid","quotas":[null,{"display_name":null,"ModelId":"gemini"}]},
              {"id":"three","email":"three@example.invalid","quotas":{"unexpected":true}},
              {"id":"four","email":"four@example.invalid","quotas":[3,{"percentage":"bad"},{"display_name":"Gemini","percentage":75}]},
              {"id":"five","email":"five@example.invalid"}
            ]
            """;
        File.WriteAllText(input, damaged);
        await files.ImportAsync(ag, input);
        CheckReadings(google);
        if (File.ReadAllText(googlePath).Contains("keep")) throw new Exception("Import leaked a credential.");
        File.WriteAllText(googlePath, damaged);
        await google.LoadAccountsAsync();
        CheckReadings(google);
        var original = google.Accounts.Single(x => x.id == "one");
        var profile = Guid.NewGuid();
        File.WriteAllText(input, $$"""
            [{"id":"cli","email":"same@example.invalid","CliProfileId":"{{profile}}","access_token":"discard"},
             {"id":"old","email":"same@example.invalid","account_id":"legacy","refresh_token":"retain"}]
            """);
        await files.ImportAsync(cx, input);
        await codex.LoadAccountsAsync();
        var cli = codex.Accounts.Single(a => a.id == "cli");
        var legacy = codex.Accounts.Single(a => a.id == "old");
        if (cli.CliProfileId != profile || cli.access_token != "" || legacy.refresh_token != "retain" ||
            (await vault.LoadTokensAsync("cli")).AccessToken is { Length: > 0 })
            throw new Exception("CLI and legacy accounts with the same email were merged.");

        File.WriteAllText(input, """[{"id":"old","email":"same@example.invalid","refresh_token":"stale"}]""");
        await files.ImportAsync(cx, input);
        File.WriteAllText(input, """[{"id":"old-backup","email":"one@example.invalid","name":"New","refresh_token":"stale"}]""");
        await files.ImportAsync(ag, input);
        if (original.name != "New" || !google.Accounts.Contains(original) || original.refresh_token != "keep" ||
            !codex.Accounts.Contains(legacy) || legacy.refresh_token != "retain" || !codex.Accounts.Contains(cli) ||
            (await vault.LoadTokensAsync("one")).RefreshToken != "keep" ||
            (await vault.LoadTokensAsync("old")).RefreshToken != "retain")
            throw new Exception("A backup replaced a current login.");
        Console.WriteLine("PASS damaged quota recovery, legacy login retention and CLI identity");
        await CheckGoogleSnapshotsAsync(files, original, input, googlePath, vault);

        async Task Reject(AiProvider provider, string json, bool failSave = false)
        {
            var path = provider == ag ? googlePath : codexPath;
            var saved = File.ReadAllText(path);
            var credentials = File.ReadAllText(vaultPath);
            var previous = files.Export(provider);
            File.WriteAllText(input, json);
            if (failSave)
            {
                File.Move(path, path + ".saved");
                Directory.CreateDirectory(path);
            }
            try
            {
                await files.ImportAsync(provider, input);
                throw new Exception("Accepted a conflicting or unwritable import.");
            }
            catch (InvalidDataException) when (!failSave) { }
            catch (Exception ex) when (failSave && ex is IOException or UnauthorizedAccessException) { }
            finally
            {
                if (failSave)
                {
                    Directory.Delete(path);
                    File.Move(path + ".saved", path);
                }
            }
            if (files.Export(provider) != previous || File.ReadAllText(path) != saved ||
                File.ReadAllText(vaultPath) != credentials || !google.Accounts.Contains(original) ||
                !codex.Accounts.Contains(legacy) || !codex.Accounts.Contains(cli))
                throw new Exception("A failed import changed live rows, the account file or vault.");
        }

        await Reject(ag, """[{"id":"new","email":"new@example.invalid","access_token":"a"},null]""");
        await Reject(ag, """[{"id":"one","email":"other@example.invalid"}]""");
        await Reject(cx, """[{"id":"one","email":"other@example.invalid"}]""");
        await Reject(cx, """[{"id":"cli","email":"other@example.invalid"}]""");
        await Reject(ag, """[{"id":"new","email":"new@example.invalid","refresh_token":"new"},{"id":"one","email":"one@example.invalid","name":"lost"}]""", true);
        await Reject(cx, """[{"id":"new","email":"new@example.invalid","refresh_token":"new"},{"id":"old","name":"lost"}]""", true);
        var key = Guid.NewGuid();
        var savedKey = key.ToString("D").ToUpperInvariant();
        File.WriteAllText(input, $$"""[{"id":"{{savedKey}}","email":"saved@example.invalid","refresh_token":"original"}]""");
        await files.ImportAsync(ag, input);
        var savedRow = google.Accounts.Single(a => a.id == savedKey);
        foreach (var format in new[] { "N", "D", "B" })
        {
            var alias = key.ToString(format);
            await Reject(ag, $$"""[{"id":"{{alias}}","email":"other@example.invalid"}]""");
            await Reject(cx, $$"""[{"id":"{{alias}}","email":"other@example.invalid"}]""");
            await Reject(cx, $$"""[{"id":"legacy-alias","account_id":"{{alias}}","email":"other@example.invalid"}]""");
            File.WriteAllText(input, $$"""[{"id":"{{alias}}","email":"SAVED@example.invalid","refresh_token":"obsolete"}]""");
            await files.ImportAsync(ag, input);
        }
        if (!ReferenceEquals(google.Accounts.Single(a => a.email == "saved@example.invalid"), savedRow) ||
            savedRow.id != savedKey || savedRow.refresh_token != "original" ||
            (await vault.LoadTokensAsync(savedKey)).RefreshToken != "original")
            throw new Exception("Equivalent GUID import changed an existing login or its vault key.");
        var cxKey = Guid.NewGuid();
        File.WriteAllText(input, $$"""[{"id":"{{cxKey:D}}","email":"cx@example.invalid","CliProfileId":"{{Guid.NewGuid()}}"}]""");
        await files.ImportAsync(cx, input);
        var claimed = codex.Accounts.Single(a => a.id == cxKey.ToString("D"));
        File.WriteAllText(input, $$"""[{"id":"{{cxKey:N}}","email":"cx@example.invalid","refresh_token":"obsolete"}]""");
        await files.ImportAsync(cx, input);
        if (!ReferenceEquals(codex.Accounts.Single(a => a.email == "cx@example.invalid"), claimed) || claimed.CliProfileId == null)
            throw new Exception("Credential backup created a second account for a CLI profile.");

        var repeated = Guid.NewGuid();
        var conflict = $$"""[{"id":"{{repeated:D}}","email":"a@example.invalid","access_token":"a"},{"id":"{{repeated:N}}","email":"b@example.invalid"}]""";
        var ambiguous = conflict.Replace("b@example.invalid", "a@example.invalid");
        foreach (var provider in new[] { ag, cx })
        {
            await Reject(provider, """[{"id":"x","email":"a@example.invalid","access_token":"a"},{"id":"x","email":"b@example.invalid"}]""");
            await Reject(provider, conflict);
            await Reject(provider, ambiguous);
            var twoVaultKeys = ambiguous.Replace(",\"access_token\":\"a\"", "");
            try
            {
                if (provider == ag) AccountFileData.Google(twoVaultKeys, out _);
                else AccountFileData.Codex(twoVaultKeys, out _);
                throw new Exception("Local load chose an ambiguous vault key.");
            }
            catch (InvalidDataException) { }
            var path = provider == ag ? googlePath : codexPath;
            var previous = files.Export(provider);
            var tokens = File.ReadAllText(vaultPath);
            File.WriteAllText(path, conflict);
            if (provider == ag) await google.LoadAccountsAsync();
            else await codex.LoadAccountsAsync();
            if (previous != files.Export(provider) || File.ReadAllText(path) != conflict || tokens != File.ReadAllText(vaultPath))
                throw new Exception("Bad local rows triggered a partial load or credential migration.");
        }
        Console.WriteLine("PASS alternate GUID forms, unchanged vault keys, duplicate and cross-provider IDs, preflight failure and two-file rollback");
        await CheckColdStartAsync(googlePath, codexPath, vaultPath, vault);
    }

    private static async Task CheckColdStartAsync(string googlePath, string codexPath, string vaultPath, TokenStorageService vault)
    {
        var key = Guid.NewGuid();
        await vault.SaveTokensAsync(key.ToString(), "shared-fixture", "shared-fixture");
        await vault.SaveTokensAsync("safe-g", "g-fixture", null);
        await vault.SaveTokensAsync("safe-c", "c-fixture", null);
        var original = File.ReadAllText(vaultPath);
        foreach (var format in new[] { "D", "N" })
        {
            File.WriteAllText(googlePath, $$"""[{"id":"{{key:D}}","email":"a@example.invalid"},{"id":"safe-g"}]""");
            File.WriteAllText(codexPath, $$"""[{"id":"{{key.ToString(format)}}","email":"b@example.invalid"},{"id":"safe-c"}]""");
            var google = new AccountManagerService(vault);
            var codex = new CodexAccountManagerService(vault);
            var startup = AccountFileData.ReadStartupAsync();
            await Task.WhenAll(google.LoadAccountsAsync(startup), codex.LoadAccountsAsync(startup));
            if (google.Accounts.Count != 2 || codex.Accounts.Count != 2 ||
                google.Accounts[0].HasGoogleLogin || !google.Accounts[0].HasError ||
                codex.Accounts[0].access_token != "" || codex.Accounts[0].refresh_token != "" || !codex.Accounts[0].HasError ||
                google.Accounts[1].access_token != "g-fixture" || codex.Accounts[1].access_token != "c-fixture")
                throw new Exception("A cold start used a shared key or hid an unrelated login.");
            var batch = new AccountDirectory(google.Accounts, codex.Accounts).RefreshBatch(null);
            if (batch.Length != 2 || batch.Any(x => !x.Account.id.StartsWith("safe-")))
                throw new Exception("A conflicting login was queued.");
            if (ProviderAccountCatalog.Project(google.Accounts[0], 0, true, false).CanRefresh ||
                ProviderAccountCatalog.Project(codex.Accounts[0], 0, true).CanRefresh)
                throw new Exception("Manual refresh was enabled for a conflicting login.");
            await google.SaveAccountsAsync();
            await codex.SaveAccountsAsync();
            if (File.ReadAllText(vaultPath) != original) throw new Exception("Saving changed a quarantined key.");
        }
        var inline = $$"""[{"id":"{{key:D}}","email":"a@example.invalid","refresh_token":"fixture-inline"}]""";
        File.WriteAllText(googlePath, inline);
        File.WriteAllText(codexPath, $$"""[{"id":"safe-c","account_id":"{{key:N}}"}]""");
        var protectedGoogle = new AccountManagerService(vault);
        await protectedGoogle.LoadAccountsAsync();
        if (!protectedGoogle.Accounts.Single().HasCredentialConflict || protectedGoogle.Accounts[0].HasGoogleLogin ||
            File.ReadAllText(googlePath) != inline || File.ReadAllText(vaultPath) != original)
            throw new Exception("Legacy workspace overlap caused an unsafe inline migration.");
        Console.WriteLine("PASS cold start isolates conflicting Google/Codex IDs and leaves independent accounts usable");
    }

    private static async Task CheckGoogleSnapshotsAsync(AccountFileService files, CloudAccount live, string input, string path,
        TokenStorageService vault)
    {
        var first = new DateTime(2026, 4, 2, 0, 0, 0, DateTimeKind.Utc);
        live.quotas = [new() { display_name = "Gemini", percentage = 88 }];
        live.last_updated = first;
        live.plan_type = "Pro";
        live.HasError = true;
        live.LastErrorMessage = "offline";
        live.credits = 17;
        live.CreditsReported = true;
        live.CreditsCheckedAt = first;
        live.CreditsStale = true;

        async Task Check(string fields, bool newQuota, bool newBalance)
        {
            File.WriteAllText(input, $$"""[{"id":"one","email":"one@example.invalid","refresh_token":"obsolete",{{fields}}}]""");
            await files.ImportAsync(AiProvider.Antigravity, input);
            var saved = AccountFileData.Google(File.ReadAllText(path), out _).Single(x => x.id == live.id);
            foreach (var row in new[] { live, saved })
            {
                if (row.plan_type != (newQuota ? "Ultra" : "Pro"))
                    throw new Exception("Plan does not match the newest quota.");
                if (row.quotas.Single().percentage != (newQuota ? 44 : 88) ||
                    row.last_updated != (newQuota ? first.AddDays(1) : first))
                    throw new Exception("A partial backup mismatched Google quotas and their timestamp.");
                if (row.CreditsReported != true || row.credits != (newBalance ? 0 : 17) ||
                    row.CreditsCheckedAt != (newBalance ? first.AddDays(1) : first) || row.CreditsStale == newBalance)
                    throw new Exception("A partial backup mismatched the Google balance and its status.");
            }
            if (live.HasError == newQuota || live.LastErrorMessage != (newQuota ? "" : "offline") || live.refresh_token != "keep")
                throw new Exception("A partial backup changed Google error or login state.");
        }

        await Check(""" "quotas":[],"plan_type":"Free","last_updated":"2026-04-09T00:00:00Z" """, false, false);
        await Check(""" "quotas":[{"percentage":20}],"credits":1 """, false, false);
        await Check("""
            "quotas":[{"percentage":20}],"last_updated":"2026-04-02T00:00:00Z",
            "credits":9,"CreditsCheckedAt":"2026-04-02T09:00:00+09:00"
            """, false, false);
        await Check("""
            "quotas":[{"percentage":20}],"plan_type":"Free","last_updated":"2026-04-01T00:00:00Z",
            "credits":0,"CreditsReported":true,"CreditsCheckedAt":"2026-04-03T00:00:00Z"
            """, false, true);
        await Check("""
            "quotas":[{"percentage":44}],"plan_type":"Ultra","last_updated":"2026-04-03T00:00:00Z",
            "credits":5,"CreditsCheckedAt":"2026-04-02T00:00:00Z"
            """, true, true);
        await Check(""" "name":"metadata only" """, true, true);
        var roundTrip = new AccountManagerService(vault);
        await roundTrip.LoadAccountsAsync();
        await roundTrip.SaveAccountsAsync();
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        var saved = document.RootElement.EnumerateArray().Single(x => x.GetProperty("id").GetString() == live.id);
        if (saved.GetProperty("credits").GetDouble() != 0 || !saved.GetProperty("CreditsReported").GetBoolean() ||
            roundTrip.Accounts.Single(x => x.id == live.id) is not { refresh_token: "keep", plan_type: "Ultra" })
            throw new Exception("An explicit zero or login failed to round-trip.");
        await Check(""" "CreditsReported":true,"CreditsCheckedAt":"2026-04-06T00:00:00Z" """, true, true);
        Console.WriteLine("PASS independent Google quota and credit snapshots, missing fields, fresh zero and login retention");
    }

    private static void CheckReadings(AccountManagerService manager)
    {
        var rows = manager.Accounts.ToDictionary(x => x.id);
        if (rows.Count != 5 || rows["one"].quotas.Count != 0 || rows["one"].refresh_token != "keep" ||
            string.IsNullOrWhiteSpace(rows["one"].DisplayName) || rows["two"].quotas.Single().display_name is null ||
            rows["three"].quotas.Count != 0 || rows["four"].quotas.Single().percentage != 75 || rows["five"].quotas.Count != 0)
            throw new Exception("A malformed quota lost the account or another reading.");
        foreach (var row in rows.Values) _ = ProviderAccountCatalog.Project(row, 0, false, false);
    }
}
