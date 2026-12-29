using AIUsageMonitor.Models;
using AIUsageMonitor.Services;

internal static class GoogleMetadataTests
{
    private sealed class Responses : HttpMessageHandler
    {
        public string Context = "{}";
        public string? Legacy;
        public int Calls;
        public bool WaitForCancellation;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (request.Headers.Authorization?.Parameter != "fixture") throw new Exception("Wrong account");
            if (WaitForCancellation) return WaitAsync(token);
            string body = request.RequestUri!.AbsolutePath switch
            {
                "/v1internal:loadCodeAssist" => Context,
                "/v1internal:fetchCredits" => Legacy ?? throw new TaskCanceledException(),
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

    internal static async Task RunAsync()
    {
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

        var stamp = row.CreditsCheckedAt;
        handler.Context = """{"currentTier":{"name":"Free"}}""";
        await Fetch();
        if (!row.CreditsStale || row.CreditsCheckedAt != stamp || row.plan_type != "Free")
            throw new Exception("Credit timeout lost the plan or changed the last reading");
        handler.Legacy = """{"credits":"7.5"}""";
        await Fetch();
        if (row.CreditsStale || row.credits != 7.5) throw new Exception("Missing standalone credits");
        handler.Context = """
            {"paidTier":{"availableCredits":[{"creditType":"GOOGLE_ONE_AI","creditAmount":5},
                {"creditType":"GOOGLE_ONE_AI","creditAmount":"NaN"}]}}
            """;
        foreach (var body in new[] { "{}", "null", """{"credits":-1}""", """{"credits":"Infinity"}""" })
        {
            handler.Legacy = body;
            await Fetch();
            if (!row.CreditsStale || row.credits != 7.5) throw new Exception("Accepted invalid or partial balance");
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
        Console.WriteLine("PASS unlinked Google, plan credits, zero, timeout, fallback and invalid balances");
    }
}
