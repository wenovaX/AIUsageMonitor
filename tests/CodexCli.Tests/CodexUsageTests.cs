using System.Net;
using System.Text.Json;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;
using static AIUsageMonitor.Services.CodexApiService;

internal static class CodexUsageTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public static async Task RunAsync(CodexCliService cli, Guid profile, string email)
    {
        CodexCreditTests.Run();
        var tokens = new TokenStorageService();
        var store = new CodexAccountManagerService(tokens);
        var handler = new Responses();
        using var client = new HttpClient(handler);
        var service = new CodexUsageService(cli, new(client), new(client), tokens, store, new(tokens));
        var row = new CodexAccount { email = email };
        await store.SaveCliLoginAsync(row, profile, "plus");
        var end = row.SubscriptionUntil;
        Check(end > DateTimeOffset.UtcNow, "New CLI login waited for a usage refresh to show its subscription");
        await store.SaveCliLoginAsync(row, profile, "pro");
        Check(row.SubscriptionUntil == null, "Mismatched login kept a previous subscription");
        await store.SaveCliLoginAsync(row, profile, "plus");
        await service.RefreshAsync(row, default, false);
        Check(row is { primaryUsedPercent: 27, secondaryUsedPercent: 55, PrimaryWindowSeconds: 18000,
            SecondaryWindowSeconds: 604800, last_updated: not null, SubscriptionUntil: not null },
            "CLI reading did not reach the account");
        await store.SaveAccountsAsync();
        var reopened = new CodexAccountManagerService(tokens);
        await reopened.LoadAccountsAsync();
        var reloaded = reopened.Accounts.Single();
        Check(reloaded.CliProfileId == profile && reloaded.SubscriptionUntil == end && reloaded.last_updated == row.last_updated &&
            reloaded.PrimaryRemainingPercent == 73 && reloaded.secondaryUsedPercent == 55,
            "CLI profile or quotas lost on reload");
        Check(!JsonFileUtility.Serialize(store.Accounts.ToList()).Contains("SubscriptionUntil", StringComparison.OrdinalIgnoreCase),
            "Token hint was copied into account storage or the export");
        var unauthorized = new HttpRequestException(null, null, HttpStatusCode.Unauthorized);
        Check(!await service.RecoverAsync(row, unauthorized, default) && handler.Calls == 0, "CLI attempted legacy auth");
        var updated = row.last_updated;
        row.email = "wrong@example.invalid";
        try { await service.RefreshAsync(row, default, false); throw new Exception("Wrong CLI identity"); }
        catch (CodexCliAuthenticationException) { }
        row.email = email;
        Check(row.last_updated == updated, "Wrong identity published a reading");
        Console.WriteLine("PASS Codex service CLI read, identity check, save and reload");
#if WINDOWS_PROJECTS
        await ActiveTerminalAsync(cli, tokens, store, row, profile);
        await WorkspaceRelinkAsync(cli, tokens, email);
#endif

        var shortWindow = new WindowSnapshot { LimitWindowSeconds = 18000, UsedPercent = 22 };
        var weekly = new WindowSnapshot { LimitWindowSeconds = 604800, UsedPercent = 75 };
        CodexUsageService.ApplyUsage(row, new()
        {
            RateLimit = new() { PrimaryWindow = weekly, SecondaryWindow = shortWindow },
            Credits = new() { HasCredits = true, Balance = JsonSerializer.SerializeToElement(0) }
        });
        Check(row is { primaryUsedPercent: 22, secondaryUsedPercent: 75, primaryWindowLabel: "5h",
            secondaryWindowLabel: "Weekly", CreditsStale: false, CreditsCheckedAt: not null, credits: 0 }, "Reversed or zero");
        CodexUsageService.ApplyUsage(row, new() { RateLimit = new() { SecondaryWindow = weekly } });
        Check(row is { primaryUsedPercent: 75, PrimaryWindowSeconds: 604800, SecondaryWindowSeconds: null,
            secondaryUsedPercent: 0, CreditsStale: true }, "Secondary-only window");
        CodexUsageService.ApplyUsage(row, new()
        {
            RateLimit = new() { PrimaryWindow = shortWindow },
            Promo = new() { Message = "To continue using Codex" }
        });
        Check(row.IsTrialExpired && row.primaryUsedPercent == 100, "Trial not blocked");
        CodexUsageService.ApplyUsage(row, new()
        {
            Credits = new() { HasCredits = true, Balance = JsonSerializer.SerializeToElement("7") }
        });
        Check(row is { credits: 7, IsTrialExpired: false, PrimaryWindowSeconds: null, PromoMessage: "" }, "Credits only");
        updated = row.last_updated;
        try { CodexUsageService.ApplyUsage(row, new()); throw new Exception("Empty reading accepted"); }
        catch (InvalidDataException) { }
        try
        {
            CodexUsageService.ApplyUsage(row, new()
            {
                PlanType = "invalid", RateLimit = new() { PrimaryWindow = new() { ResetAt = long.MaxValue } }
            });
            throw new Exception("Invalid reset accepted");
        }
        catch (ArgumentOutOfRangeException) { }
        Check(row.last_updated == updated && row.credits == 7 && row.plan_type != "invalid", "Partial publish");
        Console.WriteLine("PASS Codex windows, credits, trial and malformed reading");

        var legacy = new CodexAccount { account_id = "legacy" };
        store.Accounts.Add(legacy);
        Check(!await service.RecoverAsync(legacy, new IOException(), default), "Recovered non-auth error");
        Check(!await service.RecoverAsync(legacy, unauthorized, default), "Missing credential accepted");
        legacy.access_token = "private-access";
        await tokens.SaveTokensAsync(legacy.id, legacy.access_token, null);
        await tokens.SaveTokensAsync(legacy.account_id, legacy.access_token, "fixture-old");
        Check(await service.RecoverAsync(legacy, unauthorized, default), "Legacy fallback not recovered");
        var saved = await tokens.LoadTokensAsync(legacy.id);
        Check(saved.RefreshToken == "fixture-new" && saved.AccessToken == legacy.access_token &&
            saved.ExpiresAt > DateTime.UtcNow && handler.Calls == 1, "Token rotation lost");
        await service.RefreshAsync(legacy, default, false);
        Check(legacy.primaryUsedPercent == 38, "Recovered usage");
        var previous = legacy.last_updated;
        // Preserve the legacy null-response behavior during extraction. A null response
        // currently completes without changing the last successful reading.
        handler.NullUsage = true;
        await service.RefreshAsync(legacy, default, false);
        Check(legacy.last_updated == previous && legacy.primaryUsedPercent == 38, "Null usage changed the account");
        handler.NullUsage = false;
        handler.Rotate = false;
        legacy.refresh_token = "";
        Check(await service.RecoverAsync(legacy, new HttpRequestException(null, null, HttpStatusCode.Forbidden), default)
            && legacy.refresh_token == "fixture-new" && (await tokens.LoadTokensAsync(legacy.id)).RefreshToken == "fixture-new",
            "Refresh token lost when server omitted replacement");
        using var cancel = new CancellationTokenSource();
        handler.BeforeResponse = cancel.Cancel;
        try { await service.RefreshAsync(legacy, cancel.Token, false); throw new Exception("Canceled refresh accepted"); }
        catch (OperationCanceledException) { }
        handler.BeforeResponse = () => legacy.CliProfileId = Guid.NewGuid();
        try { await service.RefreshAsync(legacy, default, false); throw new Exception("Reconnected account accepted"); }
        catch (OperationCanceledException) { }
        legacy.CliProfileId = null;
        handler.BeforeResponse = () =>
        {
            store.Accounts.Remove(legacy);
            store.Accounts.Add(new() { id = legacy.id });
        };
        try { await service.RefreshAsync(legacy, default, false); throw new Exception("Replaced account accepted"); }
        catch (OperationCanceledException) { }
        Check(legacy.last_updated == previous && store.Accounts.Last().last_updated is null, "Late response applied");
        Console.WriteLine("PASS simulated legacy recovery, cancellation and account replacement");
        await CheckRecoveryIsolationAsync(cli, tokens, unauthorized);
    }

    private static async Task CheckRecoveryIsolationAsync(CodexCliService cli, TokenStorageService tokens, Exception error)
    {
        var store = new CodexAccountManagerService(tokens);
        var handler = new Responses();
        using var client = new HttpClient(handler);
        var google = new AccountManagerService(tokens);
        var service = new CodexUsageService(cli, new(client), new(client), tokens, store, google);
        var workspace = Guid.NewGuid();
        var row = new CodexAccount { email = "first@example.invalid", account_id = workspace.ToString() };
        var other = new CodexAccount { email = "second@example.invalid", account_id = row.account_id };
        store.Accounts.Add(row);
        store.Accounts.Add(other);
        await tokens.SaveTokensAsync(row.account_id, null, "fixture-old");
        Check(!await service.RecoverAsync(row, error, default) && handler.Calls == 0,
            "Ambiguous workspace fallback reached OAuth");

        store.Accounts.Remove(other);
        Check(!await service.RecoverAsync(row, error, default) && handler.Calls == 0,
            "Removing another workspace member made an unowned login eligible");
        row.access_token = "own-access";
        await tokens.SaveTokensAsync(row.id, row.access_token, null);
        await tokens.SaveTokensAsync(row.account_id, "different-access", "fixture-old");
        Check(!await service.RecoverAsync(row, error, default) && handler.Calls == 0,
            "A different workspace login replaced the remaining account");
        await tokens.SaveTokensAsync(row.account_id, row.access_token, "fixture-old");
        store.Accounts.Add(other);
        other.account_id = "";
        other.refresh_token = "fixture-old";
        Check(!await service.RecoverAsync(row, error, default) && handler.Calls == 0,
            "Workspace fallback used another member's credential");
        other.refresh_token = "";
        other.id = workspace.ToString("N").ToUpperInvariant();
        other.CliProfileId = Guid.NewGuid();
        Check(!await service.RecoverAsync(row, error, default) && handler.Calls == 0,
            "Workspace fallback reused another row's key");
        store.Accounts.Remove(other);
        google.Accounts.Add(new() { id = other.id });
        Check(!await service.RecoverAsync(row, error, default) && handler.Calls == 0,
            "Workspace fallback reused a Google row's key");
        google.Accounts.Clear();

        var path = AppDataPaths.GetDataFilePath("tokens.json");
        var intact = await File.ReadAllTextAsync(path);
        var records = JsonSerializer.Deserialize<Dictionary<string, TokenStorageService.StoredTokenSet>>(intact)!;
        records[row.id] = new() { RefreshToken = ProtectedSecret.Prefix + "damaged" };
        var damaged = JsonSerializer.Serialize(records);
        await File.WriteAllTextAsync(path, damaged);
        try
        {
            Check(!await service.RecoverAsync(row, error, default) && handler.Calls == 0 &&
                await File.ReadAllTextAsync(path) == damaged, "Damaged row treated as absent");
        }
        finally { await File.WriteAllTextAsync(path, intact); }

        handler.BeforeResponse = () => store.Accounts.Add(other);
        Check(!await service.RecoverAsync(row, error, default) && handler.Calls == 1 &&
            row.access_token == "own-access" && row.refresh_token == "" &&
            string.IsNullOrEmpty((await tokens.LoadTokensAsync(row.id)).RefreshToken) &&
            (await tokens.LoadTokensAsync(row.account_id)).RefreshToken == "fixture-old",
            "Late ownership conflict published or saved a credential");

        handler.BeforeResponse = null;
        await tokens.SaveTokensAsync(row.id, null, "fixture-old");
        other.id = Guid.NewGuid().ToString();
        other.account_id = row.id;
        Check(!await service.RecoverAsync(row, error, default) && handler.Calls == 1,
            "Recovery reused a shared destination key");
        other.account_id = row.account_id;
        Check(await service.RecoverAsync(row, error, default) && handler.Calls == 2 &&
            (await tokens.LoadTokensAsync(row.id)).RefreshToken == "fixture-new" &&
            (await tokens.LoadTokensAsync(row.account_id)).RefreshToken == "fixture-old",
            "Private row credentials unavailable for shared workspace");
        var before = await tokens.LoadTokensAsync(row.id);
        try
        {
            await tokens.CommitLoginAsync(row.id, "discard", "discard", () => throw new OperationCanceledException(), 60);
            throw new Exception("Canceled credential commit accepted");
        }
        catch (OperationCanceledException) { }
        Check(before.ExpiresAt > DateTime.UtcNow && await tokens.LoadTokensAsync(row.id) == before,
            "Canceled credential commit lost the original login or expiry");
        Console.WriteLine("PASS Codex legacy recovery isolation and late ownership conflict");
    }

#if WINDOWS_PROJECTS
    private static async Task WorkspaceRelinkAsync(CodexCliService cli, TokenStorageService vault, string email)
    {
        const string legacy = "legacy-workspace";
        var live = Guid.NewGuid();
        var candidate = Guid.NewGuid();
        var home = Directory.CreateDirectory(LocalAppData.ProfileDirectory(live)).FullName;
        var staging = Directory.CreateDirectory(LocalAppData.ProfileDirectory(candidate)).FullName;
        var path = Path.Combine(home, "auth.json");
        var stagedPath = Path.Combine(staging, "auth.json");
        var history = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "sessions")).FullName, "keep");
        var rows = AppDataPaths.GetDataFilePath(CodexAccountManagerService.FileName);
        var previous = File.ReadAllBytes(rows);

        string Login(string workspace)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
            {
                ["email"] = email,
                ["https://api.openai.com/auth"] = new { chatgpt_account_id = workspace, chatgpt_plan_type = "free" }
            });
            var jwt = $"header.{System.Buffers.Text.Base64Url.EncodeToString(payload)}.signature";
            return JsonSerializer.Serialize(new
            {
                tokens = new { account_id = workspace, id_token = jwt, access_token = "temporary-access" }
            });
        }
        using var http = new HttpClient(new ActiveUsageHandler());
        async Task VerifyAsync(CodexAccountManagerService owner, bool accepted)
        {
            var service = new CodexUsageService(cli, new(http), new(http), vault, owner, new(vault));
            var account = owner.Accounts.Single();
            using var held = WindowsCliTerminal.Reserve(home);
            try
            {
                await service.RefreshAsync(account, default, false);
                Check(accepted && account.secondaryUsedPercent == 87, "Different CLI workspace accepted");
            }
            catch (TerminalBusyException)
            {
                Check(!accepted, "Legacy vault key blocked the newly verified CLI workspace");
            }
            Check(account.CliProfileId == live && account.account_id == legacy && File.ReadAllText(history) == "keep",
                "Binding changed the legacy key, profile or history");
        }

        try
        {
            File.WriteAllText(history, "keep");
            File.WriteAllText(path, Login(legacy));
            File.WriteAllText(stagedPath, Login("one"));
            var store = new CodexAccountManagerService(vault);
            var account = new CodexAccount { email = email, account_id = legacy };
            await store.SaveCliLoginAsync(account, live, "free");
            Task SwapAsync() => TerminalProtection.ReauthenticateAsync(live, candidate,
                () => store.SaveCliLoginAsync(account, live, "free"));
            await SwapAsync();
            await VerifyAsync(store, true);
            var stored = File.ReadAllText(rows);
            Check(!stored.Contains("\"one\"") && !stored.Contains("temporary-access"),
                "Active workspace or credential leaked into account storage");

            var reopened = new CodexAccountManagerService(vault);
            await reopened.LoadAccountsAsync();
            await VerifyAsync(reopened, true);
            File.WriteAllText(path, Login("different"));
            await VerifyAsync(reopened, false);
            File.WriteAllText(path, Login("one"));

            // The write fails after the new login has been swapped into the same home.
            using (File.OpenHandle(rows, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { await SwapAsync(); throw new Exception("Locked workspace write succeeded"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            Check(File.ReadAllText(rows) == stored && File.ReadAllText(path) == Login("one") &&
                  File.ReadAllText(stagedPath) == Login(legacy), "Failed re-link damaged credentials");
            await VerifyAsync(store, true);
            Console.WriteLine("PASS active Codex workspace re-link, free plan, legacy key, restart and rollback");
        }
        finally
        {
            File.WriteAllBytes(rows, previous);
            LocalAppData.DeleteProfile(live);
            LocalAppData.DeleteProfile(candidate);
        }
    }

    private sealed class ActiveUsageHandler : HttpMessageHandler
    {
        internal int Reads;
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal string Result = Good;
        internal Action? BeforeResponse;
        internal const string Good = """
            {"account_id":"one","plan_type":"plus","rate_limit":{
              "primary_window":{"used_percent":0,"limit_window_seconds":18000,"reset_at":1900000000},
              "secondary_window":{"used_percent":87,"limit_window_seconds":604800,"reset_at":1900604800}
            },"credits":{"has_credits":true,"balance":"12"}}
            """;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Check(request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri ==
                "https://chatgpt.com/backend-api/wham/usage" && request.Content == null &&
                request.Headers.Authorization?.ToString() == "Bearer temporary-access" &&
                request.Headers.GetValues("ChatGPT-Account-Id").Single() == "one",
                "Active terminal used a different credential, route or workspace");
            Reads++;
            BeforeResponse?.Invoke();
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Result) });
        }
    }

    private static async Task ActiveTerminalAsync(CodexCliService cli, TokenStorageService vault,
        CodexAccountManagerService store, CodexAccount row, Guid profile)
    {
        var handler = new ActiveUsageHandler();
        using var http = new HttpClient(handler);
        var service = new CodexUsageService(cli, new(http), new(http), vault, store, new(vault));
        var home = LocalAppData.ProfileDirectory(profile);
        var path = Path.Combine(home, "auth.json");
        var starts = Path.Combine(home, "starts");
        int before = File.ReadAllLines(starts).Length;
        var original = File.ReadAllText(path);
        var until = row.SubscriptionUntil;
        var email = row.email;
        var fixture = original.Replace("\"tokens\":{",
            "\"tokens\":{\"access_token\":\"temporary-access\",\"refresh_token\":\"terminal-only\",");
        try
        {
            File.WriteAllText(path, fixture);
            using var held = WindowsCliTerminal.Reserve(home);
            await service.RefreshAsync(row, default, false);
            Check(handler.Reads == 1 && row.primaryUsedPercent == 0 && row.secondaryUsedPercent == 87 &&
                row.credits == 12 && until == row.SubscriptionUntil && row.account_id.Length == 0 &&
                row.access_token.Length == 0 && row.refresh_token.Length == 0, "Invalid active read");
            var stamp = row.last_updated;
            async Task Deferred(int reads)
            {
                var previous = handler.Reads;
                try { await service.RefreshAsync(row, default, false); throw new Exception("Unsafe active read"); }
                catch (TerminalBusyException) { }
                Check(handler.Reads == previous + reads && row.last_updated == stamp &&
                    row.secondaryUsedPercent == 87 && row.SubscriptionUntil == until, "Active read lost cached quotas");
            }
            handler.Status = HttpStatusCode.Unauthorized;
            await Deferred(1);
            handler.Status = HttpStatusCode.Forbidden;
            await Deferred(1);
            handler.Status = HttpStatusCode.OK;
            foreach (var response in new[] { "null", "{}", "{",
                ActiveUsageHandler.Good.Replace("\"one\"", "\"one\",\"email\":\"other-member@example.invalid\""),
                ActiveUsageHandler.Good.Replace("one", "other"), ActiveUsageHandler.Good.Replace("\"used_percent\":0,", "") })
            {
                handler.Result = response;
                await Deferred(1);
            }
            handler.Result = ActiveUsageHandler.Good;
            row.email = "another@example.invalid";
            await Deferred(0);
            row.email = email;
            row.account_id = "other";
            await Deferred(0);
            row.account_id = "";
            Check(File.ReadAllText(path) == fixture, "Active read changed login data");
            handler.BeforeResponse = () => File.WriteAllText(path, fixture.Replace("temporary-access", "rotated"));
            await Deferred(1);
            Check(File.ReadAllText(path).Contains("rotated"), "Terminal credential rotation was reverted");
            handler.BeforeResponse = null;
            foreach (var bad in new[] { "{", original, fixture.Replace("one", "other"), new string('x', 262145) })
            {
                File.WriteAllText(path, bad);
                await Deferred(0);
            }
            Check(File.ReadAllLines(starts).Length == before && TerminalSessions.IsBusy(profile) &&
                !JsonFileUtility.Serialize(store.Accounts.ToList()).Contains("temporary-access"),
                "Another CLI started or credential escaped the read");
        }
        finally
        {
            File.WriteAllText(path, original);
            row.email = email;
            row.account_id = "";
        }
        await service.RefreshAsync(row, default, false);
        Check(row.primaryUsedPercent == 27 && row.secondaryUsedPercent == 55 &&
            File.ReadAllLines(starts).Length == before + 1, "Normal CLI refresh missing after exit");
        Console.WriteLine("PASS active Codex read only, identity change, partial data, 401/403 and normal read after exit");
    }
#endif

    private sealed class Responses : HttpMessageHandler
    {
        internal int Calls;
        internal bool NullUsage;
        internal bool Rotate = true;
        internal Action? BeforeResponse;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (request.RequestUri!.AbsolutePath == "/oauth/token")
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Check(body.RootElement.GetProperty("refresh_token").GetString() == (Rotate ? "fixture-old" : "fixture-new"), "Wrong token");
                BeforeResponse?.Invoke();
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent(Rotate ? """{"access_token":"fixture","refresh_token":"fixture-new","expires_in":3600}"""
                        : """{"access_token":"fixture","expires_in":3600}""")
                };
            }
            Check(request.Headers.Authorization?.Parameter == "fixture" &&
                request.Headers.GetValues("ChatGPT-Account-Id").Single() == "legacy", "Wrong account");
            BeforeResponse?.Invoke();
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(NullUsage ? "null" : """{"rate_limit":{"primary_window":{"used_percent":38,"limit_window_seconds":18000}}}""")
            };
        }
    }
}
