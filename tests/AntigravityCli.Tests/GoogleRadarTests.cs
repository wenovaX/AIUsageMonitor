using AIUsageMonitor.Models;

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
    private sealed class Google : HttpMessageHandler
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
                _ when path.EndsWith(":fetchAvailableModels") => """{"models":{"gemini":{"quotaInfo":{"remainingFraction":0.5}}}}""",
                _ => throw new InvalidOperationException("Unexpected Google request")
            };
            return new() { Content = new StringContent(body) };
        }
    }

    internal static async Task RunAsync()
    {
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
