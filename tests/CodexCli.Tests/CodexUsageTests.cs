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
        var tokens = new TokenStorageService();
        var store = new CodexAccountManagerService(tokens);
        var handler = new Responses();
        using var client = new HttpClient(handler);
        var service = new CodexUsageService(cli, new(client), new(client), tokens, store);
        var row = new CodexAccount { email = email, CliProfileId = profile };
        store.Accounts.Add(row);
        await service.RefreshAsync(row, default, false);
        Check(row is { primaryUsedPercent: 27, secondaryUsedPercent: 55, PrimaryWindowSeconds: 18000,
            SecondaryWindowSeconds: 604800, last_updated: not null, SubscriptionUntil: not null },
            "CLI reading did not reach the account");
        await store.SaveAccountsAsync();
        var reopened = new CodexAccountManagerService(tokens);
        await reopened.LoadAccountsAsync();
        var reloaded = reopened.Accounts.Single();
        Check(reloaded.CliProfileId == profile && reloaded.last_updated == row.last_updated &&
            reloaded.PrimaryRemainingPercent == 73 && reloaded.secondaryUsedPercent == 55,
            "CLI profile or quotas lost on reload");
        var unauthorized = new HttpRequestException(null, null, HttpStatusCode.Unauthorized);
        Check(!await service.RecoverAsync(row, unauthorized, default) && handler.Calls == 0, "CLI attempted legacy auth");
        var updated = row.last_updated;
        row.email = "wrong@example.invalid";
        try { await service.RefreshAsync(row, default, false); throw new Exception("Wrong CLI identity"); }
        catch (CodexCliAuthenticationException) { }
        row.email = email;
        Check(row.last_updated == updated, "Wrong identity published a reading");
        Console.WriteLine("PASS Codex service CLI read, identity check, save and reload");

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
        await tokens.SaveTokensAsync(legacy.account_id, null, "fixture-old");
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
    }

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
