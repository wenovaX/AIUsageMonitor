using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AIUsageMonitor.Services;

[JsonSerializable(typeof(OpenAITokenResponse))]
internal partial class OpenAITokenJson : JsonSerializerContext;

public class OpenAIAuthService
{
	private const string ClientId = "app_EMoamEEZ73f0CkXaXp7hrann";
	private const string TokenEndpoint = "https://auth.openai.com/oauth/token";
	private const string Scopes = "openid profile email";
	private readonly HttpClient _httpClient;

	public OpenAIAuthService() : this(new HttpClient()) { }

	internal OpenAIAuthService(HttpClient client) => _httpClient = client;

	// Refresh credentials for accounts registered before Codex CLI support.
	public async Task<OpenAITokenResponse> RefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint);
		request.Headers.Add("Accept", "application/json");
		request.Content = new StringContent(
			new JsonObject
			{
				["client_id"] = ClientId,
				["grant_type"] = "refresh_token",
				["refresh_token"] = refreshToken,
				["scope"] = Scopes,
			}.ToJsonString(),
			Encoding.UTF8,
			"application/json");

		using var response = await _httpClient.SendAsync(request, cancellationToken);
		var json = await response.Content.ReadAsStringAsync(cancellationToken);

		if (!response.IsSuccessStatusCode)
			throw new Exception($"Token refresh failed ({response.StatusCode})");

		return JsonSerializer.Deserialize(json, OpenAITokenJson.Default.OpenAITokenResponse)
			?? throw new Exception("Failed to parse refresh response.");
	}
}

public class OpenAITokenResponse
{
	public string access_token { get; set; } = "";
	public string refresh_token { get; set; } = "";
	public int expires_in { get; set; }
}
