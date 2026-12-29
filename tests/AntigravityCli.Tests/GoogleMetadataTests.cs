using AIUsageMonitor.Models;
using AIUsageMonitor.Services;

internal static class GoogleMetadataTests
{
    private sealed class Responses : HttpMessageHandler
    {
        public string Context = "{}";
        public bool RejectContext;
        public int Calls;
        public bool WaitForCancellation;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (request.Headers.Authorization?.Parameter != "fixture") throw new Exception("Wrong account");
            if (WaitForCancellation) return WaitAsync(token);
            if (RejectContext && request.RequestUri!.AbsolutePath == "/v1internal:loadCodeAssist")
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
            string body = request.RequestUri!.AbsolutePath switch
            {
                "/v1internal:loadCodeAssist" => Context,
                "/v1internal:fetchAvailableModels" =>
                    """{"models":{"gemini":{"quotaInfo":{"remainingFraction":0.5}}}}""",
                _ => throw new Exception("Unexpected endpoint")
            };
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(body) });
        }
        private static async Task<HttpResponseMessage> WaitAsync(CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }
    }

    private sealed class PendingRequest
    {
        internal readonly TaskCompletionSource<CancellationToken> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<HttpResponseMessage> Response = new();
        internal void Reply(string json) => Response.SetResult(new HttpResponseMessage { Content = new StringContent(json) });
    }

    private sealed class QuotaRequests : HttpMessageHandler
    {
        internal readonly PendingRequest Context = new(), Models = new(), NextModels = new();
        internal int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            var uri = request.RequestUri!;
            var pending = uri.AbsolutePath switch
            {
                "/v1internal:loadCodeAssist" => Context,
                "/v1internal:fetchAvailableModels" when uri.Host == "daily-cloudcode-pa.sandbox.googleapis.com" => Models,
                "/v1internal:fetchAvailableModels" when uri.Host == "daily-cloudcode-pa.googleapis.com" => NextModels,
                _ => throw new Exception("Unexpected quota endpoint")
            };
            pending.Started.SetResult(token);
            return pending.Response.Task;
        }
    }

    private static async Task QuotaRequestsAsync(bool cancel)
    {
        var requests = new QuotaRequests();
        using var client = new HttpClient(requests);
        using var stop = new CancellationTokenSource();
        var timeout = TimeSpan.FromSeconds(5);
        var timing = new AntigravityTiming(1);
        var api = new GoogleApiService(client);
        var context = api.ReadQuotaContextAsync("fixture", stop.Token, timing);
        var fetch = api.FetchQuotaAsync("fixture", stop.Token, timing, context);
        await requests.Context.Started.Task.WaitAsync(timeout);
        if (requests.Calls != 1) throw new Exception("Quota requests started before project context");
        requests.Context.Reply("""{"paidTier":{"name":"Pro"}}""");

        var modelToken = await requests.Models.Started.Task.WaitAsync(timeout);
        if (requests.Calls != 2 || fetch.IsCompleted || !context.IsCompletedSuccessfully ||
            await context is not { tier: "Pro", credits: null } || timing.Credits != AgyOutcome.Missing)
            throw new Exception("Quota context must be available before the model response, without extra requests");
        if (cancel)
        {
            stop.Cancel();
            if (!modelToken.IsCancellationRequested || fetch.IsCompleted)
                throw new Exception("Quota cancellation abandoned a pending model request");
            requests.Models.Response.SetCanceled(modelToken);
            try
            {
                await fetch.WaitAsync(timeout);
                throw new Exception("Canceled quota was accepted");
            }
            catch (OperationCanceledException) when (fetch.IsCanceled && requests.Calls == 2) { }
            timing.Finish(true);
            if (timing.Credits != AgyOutcome.Missing || timing.Models != AgyOutcome.Canceled ||
                timing[AgyStage.Models] < 0 || timing[AgyStage.Credits] != -1)
                throw new Exception("Missing credit outcome changed on caller cancellation");
            return;
        }

        requests.Models.Reply("""{"models":{"chat_internal":{"quotaInfo":{"remainingFraction":1}}}}""");
        await requests.NextModels.Started.Task.WaitAsync(timeout);
        requests.NextModels.Reply("""{"models":{"gemini":{"quotaInfo":{"remainingFraction":0.5}}}}""");
        var quota = await fetch.WaitAsync(timeout);
        if (timing.Models != AgyOutcome.Ok || timing.Context != AgyOutcome.Ok || timing.Credits != AgyOutcome.Missing ||
            requests.Calls != 3 || quota.PlanType != "Pro" || quota.Credits != null ||
            !quota.models.Values.Any(model => model.ModelId == "gemini" && model.RemainingFraction == 0.5))
            throw new Exception("Quota refresh lost model fallback or invented a balance");
    }

    private static async Task MissingCreditsAsync()
    {
        var requests = new Responses { Context = """{"paidTier":{"name":"Pro"}}""" };
        using var client = new HttpClient(requests);
        using var caller = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var radar = new GoogleRadarService(new GoogleApiService(client), new OAuthService());
        var stamp = DateTimeOffset.UtcNow.AddMinutes(-30);
        // No email, so this fixture cannot launch the shared CLI.
        var account = new CloudAccount
        {
            access_token = "fixture", credits = 42, CreditsReported = true, CreditsCheckedAt = stamp
        };
        await radar.UpdateAccountDataAsync(account, caller.Token).WaitAsync(caller.Token);
        if (requests.Calls != 2 ||
            account.plan_type != "Pro" || account.quotas.Single().RemainingPercent != 50 ||
            !account.CreditsStale || account.credits != 42 || account.CreditsCheckedAt != stamp ||
            !account.HasCreditBalance || account.access_token != "fixture")
            throw new Exception("Missing context balance triggered a redundant request or discarded the previous balance");
        Console.WriteLine("PASS missing context balance keeps fresh quota and stale balance");
    }

    internal static async Task RunAsync()
    {
        await QuotaRequestsAsync(cancel: false);
        await QuotaRequestsAsync(cancel: true);
        Console.WriteLine("PASS quota requests preserve model fallback and drain on cancellation");
        await MissingCreditsAsync();

        var linked = new CloudAccount { plan_type = "Pro" };
        if (GoogleRadarService.NeedsCreditsAfterLink(linked)) throw new Exception("Unlinked CLI credit read");
        linked.access_token = "fixture";
        if (!GoogleRadarService.NeedsCreditsAfterLink(linked)) throw new Exception("Missing Pro credit follow-up");
        new GoogleAccountMetadata(null, null, "Ultra", 0).ApplyTo(linked);
        if (GoogleRadarService.NeedsCreditsAfterLink(linked)) throw new Exception("Redundant zero balance read");
        new GoogleAccountMetadata(null, null, null, null).ApplyTo(linked);
        if (!GoogleRadarService.NeedsCreditsAfterLink(linked)) throw new Exception("Missed stale Ultra balance");
        linked.plan_type = "Free";
        if (GoogleRadarService.NeedsCreditsAfterLink(linked)) throw new Exception("Free CLI credit read");

        var handler = new Responses();
        using var client = new HttpClient(handler);
        var api = new GoogleApiService(client);
        var row = new CloudAccount { CreditsStale = true };
        async Task Fetch() => (await GoogleAccountMetadata.FetchAsync(api, row, default, justAuthorized: true)).ApplyTo(row);
        await Fetch();
        if (handler.Calls != 0 || row.CreditsStale || row.HasCreditBalance)
            throw new Exception("Unlinked account incorrectly marked stale");

        row.access_token = "fixture";
        row.refresh_token = "fixture-refresh";
        handler.Context = """
            {"paidTier":{"name":"Pro","availableCredits":[
                {"creditType":"OTHER","creditAmount":"100"},
                {"creditType":"GOOGLE_ONE_AI","creditAmount":"12"},
                {"creditType":"GOOGLE_ONE_AI","creditAmount":3}]}}
            """;
        await Fetch();
        if (handler.Calls != 1 || row.credits != 15 || row.plan_type != "Pro" || !row.HasCreditBalance ||
            row.CreditsCheckedAt == null || row.CreditsStale) throw new Exception("Missed plan balance");
        handler.Context = """{"paidTier":{"availableCredits":[{"creditType":"GOOGLE_ONE_AI","creditAmount":"0"}]}}""";
        await Fetch();
        if (handler.Calls != 2 || row.credits != 0 || !row.HasCreditBalance || row.CreditsStale)
            throw new Exception("Reported zero ignored");

        var timing = new AntigravityTiming(1);
        var quota = await api.FetchQuotaAsync("fixture", default, timing);
        if (handler.Calls != 4 || quota.Credits != 0 || quota.models.Count != 1 || timing.Credits != AgyOutcome.Ok ||
            timing[AgyStage.Context] < 0 || timing[AgyStage.Models] < 0 || timing[AgyStage.Credits] != -1)
            throw new Exception("Quota refresh ignored a reported zero or requested redundant credits");
        handler.Context = """{"paidTier":{"name":"Pro","availableCredits":[{"creditType":"GOOGLE_ONE_AI","creditAmount":15}]}}""";
        quota = await api.FetchQuotaAsync("fixture");
        if (handler.Calls != 6 || quota.Credits != 15 || quota.PlanType != "Pro")
            throw new Exception("Quota refresh missed project credits");
        handler.Context = "{}";
        if ((await api.FetchQuotaAsync("fixture")).Credits != null || handler.Calls != 8)
            throw new Exception("Missing plan balance triggered a redundant request or invented a balance");
        handler.RejectContext = true;
        timing = new AntigravityTiming(1);
        quota = await api.FetchQuotaAsync("fixture", default, timing);
        if (handler.Calls != 10 || quota.Credits != null || quota.models.Count != 1 ||
            timing.Context != AgyOutcome.Failed || timing.Credits != AgyOutcome.Failed)
            throw new Exception("Context failure lost the quota or was mislabeled as a missing balance");
        handler.RejectContext = false;
        Console.WriteLine("PASS quota refresh reads plan credits, distinguishes missing, zero and failed without extra requests");

        var stamp = row.CreditsCheckedAt;
        handler.Context = """{"currentTier":{"name":"Free"}}""";
        await Fetch();
        if (handler.Calls != 11 || !row.CreditsStale || row.CreditsCheckedAt != stamp || row.plan_type != "Free")
            throw new Exception("Missing credits lost the plan, changed the last reading or made a redundant request");
        handler.Context = """{"paidTier":{"availableCredits":[{"creditType":"GOOGLE_ONE_AI","creditAmount":"7.5"}]}}""";
        await Fetch();
        if (row.CreditsStale || row.credits != 7.5) throw new Exception("Failed to recover the plan balance");
        stamp = row.CreditsCheckedAt;
        foreach (var amount in new[] { "{}", "null", "-1", "\"Infinity\"", "\"NaN\"" })
        {
            handler.Context = $$$"""
                {"paidTier":{"availableCredits":[{"creditType":"GOOGLE_ONE_AI","creditAmount":5},
                    {"creditType":"GOOGLE_ONE_AI","creditAmount":{{{amount}}}}]}}
                """;
            await Fetch();
            if (!row.CreditsStale || row.credits != 7.5 || row.CreditsCheckedAt != stamp)
                throw new Exception("Accepted invalid or partial balance");
        }
        handler.WaitForCancellation = true;
        using var cancel = new CancellationTokenSource();
        var identity = api.GetUserInfoAsync("fixture", cancel.Token);
        if (identity.IsCompleted) throw new Exception("Expected an in-flight identity lookup");
        cancel.Cancel();
        try
        {
            await identity.WaitAsync(TimeSpan.FromSeconds(1));
            throw new Exception("Canceled identity was accepted");
        }
        catch (OperationCanceledException) when (identity.IsCanceled) { }
        Console.WriteLine("PASS cancel in-flight Google identity lookup");
        Console.WriteLine("PASS unlinked Google, plan credits, zero, missing and invalid balances");
    }
}
