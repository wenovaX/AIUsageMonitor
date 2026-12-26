namespace AIUsageMonitor.Services;

public class OAuthService
{
    private const int Port = 9988;
    private readonly string _redirectUri = $"http://localhost:{Port}/oauth-callback";
    internal async Task<Models.TokenResponse> AuthorizeAsync(GoogleApiService api, CancellationToken token)
    {
        // State and proof belong to a single browser attempt, never to the singleton.
        string state = LocalOAuthCallbackListener.CreateState();
        string verifier = OAuthProof.CreateVerifier();
        var url = api.GetAuthUrl(_redirectUri, state, OAuthProof.Challenge(verifier));
        var code = await LocalOAuthCallbackListener.ReceiveCodeAsync(_redirectUri, url, state, "Google", token);
        token.ThrowIfCancellationRequested();
        return await api.ExchangeCodeAsync(code, _redirectUri, verifier, token);
    }
}
