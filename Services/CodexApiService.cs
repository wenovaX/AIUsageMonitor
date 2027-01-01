using System.Globalization;
using System.Text.Json;
using AIUsageMonitor.Localization;
using System.Text.Json.Serialization;

namespace AIUsageMonitor.Services;

[JsonSerializable(typeof(CodexApiService.CodexUsageResponse))]
internal partial class CodexUsageJson : JsonSerializerContext;

public class CodexApiService
{
	private const string UsageEndpoint = "https://chatgpt.com/backend-api/wham/usage";
	private readonly HttpClient _httpClient;

	public CodexApiService() : this(new HttpClient(new HttpClientHandler
	{
		AllowAutoRedirect = false, UseCookies = false
	})) { }

	internal CodexApiService(HttpClient client) => _httpClient = client;

	public class CodexUsageResponse
	{
		[JsonPropertyName("account_id")]
		public string AccountId { get; set; } = "";

#if WINDOWS_PROJECTS
		[JsonInclude, JsonPropertyName("email")]
		internal string? Email { get; set; }
#endif

		[JsonIgnore]
		public DateTimeOffset? SubscriptionUntil { get; set; }

		[JsonPropertyName("plan_type")]
		public string PlanType { get; set; } = "";

		[JsonPropertyName("rate_limit")]
		public RateLimitDetails? RateLimit { get; set; }

		[JsonPropertyName("credits")]
		public CreditDetails? Credits { get; set; }

		[JsonPropertyName("promo")]
		public PromoDetails? Promo { get; set; }
	}

	public class PromoDetails
	{
		[JsonPropertyName("message")]
		public string Message { get; set; } = "";
	}

	public class RateLimitDetails
	{
		[JsonPropertyName("primary_window")]
		public WindowSnapshot? PrimaryWindow { get; set; }

		[JsonPropertyName("secondary_window")]
		public WindowSnapshot? SecondaryWindow { get; set; }
	}

	public class WindowSnapshot
	{
		internal bool HasUsedPercent { get; private set; }

		[JsonPropertyName("used_percent")]
		public int UsedPercent
		{
			get;
			set { field = value; HasUsedPercent = true; }
		}

		[JsonPropertyName("reset_at")]
		public long ResetAt { get; set; }

		[JsonPropertyName("limit_window_seconds")]
		public int LimitWindowSeconds { get; set; }
	}

	public class CreditDetails
	{
		[JsonPropertyName("has_credits")]
		public bool HasCredits { get; set; }

		[JsonPropertyName("unlimited")]
		public bool Unlimited { get; set; }

		[JsonPropertyName("balance")]
		public JsonElement? Balance { get; set; }

		public double? GetBalance()
		{
			if (Balance is not { } raw) return null;
			// Both API representations use a decimal point, never a grouping separator.
			double amount = 0;
			bool parsed = raw.ValueKind switch
			{
				JsonValueKind.Number => raw.TryGetDouble(out amount),
				JsonValueKind.String => double.TryParse(raw.GetString(), NumberStyles.Float,
					CultureInfo.InvariantCulture, out amount),
				_ => false
			};
			return parsed && double.IsFinite(amount) ? amount : null;
		}
	}

	/// <summary>
	/// Fetches ChatGPT usage statistics from the OpenAI backend API.
	/// </summary>
	public async Task<CodexUsageResponse?> FetchUsageAsync(string accessToken, string? accountId = null, CancellationToken cancellationToken = default)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, UsageEndpoint);
		request.Headers.Add("Authorization", $"Bearer {accessToken}");
		request.Headers.Add("User-Agent", "AIUsageMonitor");
		request.Headers.Add("Accept", "application/json");

		if (!string.IsNullOrEmpty(accountId))
			request.Headers.Add("ChatGPT-Account-Id", accountId);

		try
		{
			Log.Info("Fetching usage data from OpenAI...");
			using var response = await _httpClient.SendAsync(request, cancellationToken);
			var json = await response.Content.ReadAsStringAsync(cancellationToken);

			Log.Info($"Usage response received. Status: {response.StatusCode} (Length: {json.Length})");

			if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
				response.StatusCode == System.Net.HttpStatusCode.Forbidden)
				throw new HttpRequestException("Token expired or unauthorized. Please re-login.", null, response.StatusCode);

			if (!response.IsSuccessStatusCode)
				throw new Exception($"Usage API error ({response.StatusCode})");

			return JsonSerializer.Deserialize(json, CodexUsageJson.Default.CodexUsageResponse);
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			Log.Error("Network request failed in FetchUsageAsync", ex);
			throw;
		}
	}

	/// <summary>
	/// Formats the remaining reset time into a human-readable duration string (e.g., "now", "45m", "2h 15m").
	/// </summary>
	public static string FormatResetTime(long unixTimestamp)
	{
		var resetTime = DateTimeOffset.FromUnixTimeSeconds(unixTimestamp).LocalDateTime;
		var remaining = resetTime - DateTime.Now;

		if (remaining.TotalMinutes < 1) return LocalizationManager.Text("codex.now");
		if (remaining.TotalHours < 1) return $"{(int)remaining.TotalMinutes}m";
		if (remaining.TotalHours < 24) return $"{(int)remaining.TotalHours}h {remaining.Minutes}m";
		return $"{(int)remaining.TotalDays}d {remaining.Hours}h";
	}

	/// <summary>
	/// Formats a time window duration in seconds into a friendly name (e.g., "Weekly", "3d", "4h").
	/// </summary>
	public static string FormatWindowName(int windowSeconds)
	{
		if (windowSeconds <= 0) return LocalizationManager.Text("codex.usage_limit");
		if (windowSeconds == QuotaWindows.WeeklyWindow) return "Weekly";
		if (windowSeconds % 86400 == 0) return LocalizationManager.Format("codex.window_days", windowSeconds / 86400);
		if (windowSeconds % 3600 == 0) return $"{windowSeconds / 3600}h";
		if (windowSeconds % 60 == 0) return $"{windowSeconds / 60}m";
		return $"{windowSeconds}s";
	}
}
