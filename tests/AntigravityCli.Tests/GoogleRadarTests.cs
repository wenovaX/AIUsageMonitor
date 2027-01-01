using AIUsageMonitor.Models;
using System.Net;

namespace AIUsageMonitor.Services;

// The console tests have no MAUI dispatcher or interactive sign-in.
internal static class MainThread
{
    public static Task<T> InvokeOnMainThreadAsync<T>(Func<T> callback) => Task.FromResult(callback());
}

public sealed class OAuthService
{
    public Task<TokenResponse> AuthorizeAsync(GoogleApiService api, CancellationToken token) =>
        throw new InvalidOperationException("Unexpected interactive sign-in");
}

internal static class GoogleRadarTests
{
    private sealed class RejectedToken(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath != "/token")
                throw new Exception("Refresh continued after token was rejected");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private static async Task CheckRejectedTokensAsync()
    {
        foreach (var (status, body, reconnect) in new[]
        {
            (HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"sensitive"}""", true),
            (HttpStatusCode.Unauthorized, """{"error":"invalid_grant"}""", true),
            (HttpStatusCode.BadRequest, """{"error":"invalid_client","error_description":"invalid_grant"}""", false),
            (HttpStatusCode.BadRequest, """{"error":{"code":"invalid_grant"}}""", false),
            (HttpStatusCode.BadRequest, "invalid_grant", false),
            (HttpStatusCode.ServiceUnavailable, """{"error":"invalid_grant"}""", false),
            (HttpStatusCode.OK, "{}", false)
        })
        {
            using var client = new HttpClient(new RejectedToken(status, body));
            var api = new GoogleApiService(client);
            var radar = new GoogleRadarService(api, new OAuthService());
            var account = new CloudAccount { access_token = "old", refresh_token = "saved" };
            account.quotas.Add(new() { ModelId = "fixture", percentage = 82 });
            try
            {
                await radar.UpdateAccountDataAsync(account);
                throw new Exception("Refresh accepted a failed token exchange");
            }
            catch (HttpRequestException ex)
            {
                if ((ex is GoogleSignInRequiredException) != reconnect ||
                    status != HttpStatusCode.OK && ex.StatusCode != status ||
                    ex.ToString().Contains("sensitive"))
                    throw new Exception("Unsafe or incorrect token failure classification");
            }
            // The Mac metadata path remains optional when the independent CLI succeeds.
            var metadata = await GoogleAccountMetadata.FetchAsync(api, account, CancellationToken.None);
            if (metadata != default || account.access_token != "old" || account.refresh_token != "saved" ||
                account.quotas is not [{ percentage: 82 }] || account.last_updated.HasValue)
                throw new Exception("Rejected token changed account data");
        }
        Console.WriteLine("PASS Google invalid_grant, malformed responses, optional Mac metadata and login preservation");
    }

    private sealed class Google(DateTimeOffset? reset = null) : HttpMessageHandler
    {
        internal readonly TaskCompletionSource Context = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool RejectToken;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/token" && RejectToken) return new(System.Net.HttpStatusCode.Unauthorized);
            if (path.EndsWith(":loadCodeAssist"))
            {
                Context.SetResult();
                await Release.Task.WaitAsync(token);
            }
            string body = path switch
            {
                "/token" => """{"access_token":"new","refresh_token":"rotated"}""",
                _ when path.EndsWith(":loadCodeAssist") =>
                    """{"paidTier":{"name":"Pro","availableCredits":[{"creditType":"GOOGLE_ONE_AI","creditAmount":2}]}}""",
                _ when path.EndsWith(":fetchAvailableModels") && reset.HasValue =>
                    System.Text.Json.JsonSerializer.Serialize(new
                    {
                        models = new { gemini = new { quotaInfo = new { remainingFraction = 0.0949784, resetTime = reset } } }
                    }),
                _ when path.EndsWith(":fetchAvailableModels") => """{"models":{"gemini":{"quotaInfo":{"remainingFraction":0.5}}}}""",
                _ => throw new InvalidOperationException("Unexpected Google request")
            };
            return new() { Content = new StringContent(body) };
        }
    }

#if WINDOWS_PROJECTS
    internal static async Task CheckRunningTerminalAsync(string id)
    {
        const string email = "fixture@example.invalid";
        var forbidden = new Lazy<Task<string?>>(() => throw new Exception("Unexpected shared CLI probe"));
        var timing = new AntigravityTiming(1);
        var cli = await GoogleRadarService.ReadWindowsUsageOnWorkerAsync(id, email, default, forbidden, timing: timing,
            requestCredits: () => throw new Exception("Unexpected CLI credit lookup"));
        if (timing.Cli != AgyOutcome.Skipped || timing[AgyStage.Usage] != -1 ||
            cli is not { Linked: null, NeedsRelink: null, Quotas.Count: 0, Credits: null })
            throw new Exception("Busy agy profile was probed or its link state was inferred");

        var now = DateTimeOffset.UtcNow;
        var deadline = now.AddMinutes(10);
        var shortReset = now.AddHours(2);
        var weeklyReset = now.AddDays(3);
        var account = new CloudAccount
        {
            id = id, email = email, access_token = "fixture", plan_type = "Pro", AgyNeedsRelink = true
        };
        account.quotas.Add(new()
        {
            ModelId = "agy-gemini", percentage = 72, WindowDurationSeconds = QuotaWindows.FiveHourWindow,
            ResetAt = shortReset, CachedUntil = deadline
        });
        account.quotas.Add(new()
        {
            ModelId = "agy-gemini", percentage = 100, WindowDurationSeconds = QuotaWindows.WeeklyWindow,
            ResetAt = weeklyReset, CachedUntil = deadline
        });
        foreach (var reset in new DateTimeOffset?[] { null, weeklyReset })
        {
            var http = new Google(reset);
            http.Release.SetResult();
            using var client = new HttpClient(http);
            var radar = new GoogleRadarService(new GoogleApiService(client), new OAuthService());
            await radar.UpdateAccountDataAsync(account, batchLogin: forbidden);
            if (!account.last_updated.HasValue || account.AgyLinked || !account.AgyNeedsRelink ||
                account.credits != 2 || account.access_token != "fixture")
                throw new Exception("Active agy blocked Google HTTP or changed its CLI state");

            var card = ProviderAccountCatalog.Project(account, 1, false, account.AgyLinked, now);
            var windows = ProviderQuotaSummary.OverviewQuotas(card);
            if (windows is not [{ WindowDurationSeconds: QuotaWindows.FiveHourWindow, Used: 28 },
                                { WindowDurationSeconds: QuotaWindows.WeeklyWindow }] ||
                windows[0].ResetsAt != shortReset || windows[0].CachedUntil != deadline || windows[1].ResetsAt != weeklyReset)
                throw new Exception("Active agy lost a window or changed the unmatched 5h cache deadline");
            var weekly = windows[1];
            var badge = Localization.LocalizationManager.Text("workspace.quota_cached");
            bool cached = Views.QuotaDisplay.Countdown(card, windows, weekly, now) == badge;
            var label = Views.QuotaDisplay.RemainingLabel(weekly, now);
            if (reset == null)
            {
                if (!account.quotas.Any(q => q.WindowDurationSeconds == null && q.RemainingPercent == 50) ||
                    label != "100%" || weekly.CachedUntil != deadline || !cached)
                    throw new Exception("Google data without a reset displaced the cached weekly quota");
            }
            else if (Math.Abs(weekly.Limit - weekly.Used - 9.49784) > 1e-8 ||
                label != "9%" || weekly.CachedUntil != null || cached)
                throw new Exception("Matching Google reset did not refresh the cached 100% weekly quota");
        }
        Console.WriteLine("PASS active agy retains login and 5h cache while a matching Google reset refreshes weekly usage");
    }
#endif

    internal static async Task RunAsync()
    {
        await CheckRejectedTokensAsync();
        foreach (string scenario in new[] { "success", "cancel", "changed", "unauthorized" })
        {
            using var stop = new CancellationTokenSource();
            var http = new Google { RejectToken = scenario == "unauthorized" };
            using var client = new HttpClient(http);
            var radar = new GoogleRadarService(new GoogleApiService(client), new OAuthService());
            var account = new CloudAccount { AgyLinked = true, email = "fixture@example.com", access_token = "old", refresh_token = "saved" };
            var login = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            // Null login prevents real CLI discovery or usage.
            var batch = new Lazy<Task<string?>>(() => { login.SetResult(); return release.Task; });
            var timeout = TimeSpan.FromSeconds(5);
            var refresh = radar.UpdateAccountDataAsync(account, stop.Token, batch);
            try
            {
                if (!http.RejectToken)
                {
                    await Task.WhenAll(http.Context.Task, login.Task).WaitAsync(timeout);
                    if (account.access_token != "old" || account.quotas.Count > 0 || refresh.IsCompleted)
                        throw new Exception("Partial results applied before both providers completed");
                    if (scenario == "cancel") stop.Cancel();
                    if (scenario == "changed") account.email = "changed@example.com";
                    http.Release.SetResult();
                    release.SetResult(null);
                }
                await refresh.WaitAsync(timeout);
                if (scenario != "success" || account.AgyLinked || account.access_token != "new" || account.refresh_token != "rotated" ||
                    account.credits != 2 || account.quotas.Count == 0)
                    throw new Exception($"Incorrect Google refresh result ({scenario})");
            }
            catch (OperationCanceledException) when (scenario is "cancel" or "changed") { }
            catch (HttpRequestException) when (http.RejectToken && !batch.IsValueCreated && !http.Context.Task.IsCompleted) { }
            finally
            {
                stop.Cancel();
                release.TrySetResult(null);
                http.Release.TrySetResult();
            }
            if (scenario != "success" && (!account.AgyLinked || account.access_token != "old" || account.refresh_token != "saved" ||
                account.quotas.Count > 0 || account.CreditsReported == true))
                throw new Exception($"Discarded refresh changed account ({scenario})");
        }
        Console.WriteLine("PASS Google and CLI overlap, identity, cancellation and login preservation");
    }
}
