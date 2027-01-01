using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Diagnostics;
using AIUsageMonitor.Models;
using System.Text;

namespace AIUsageMonitor.Services;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(TokenResponse))]
[JsonSerializable(typeof(UserInfo))]
internal partial class GoogleResponseJson : JsonSerializerContext;

public class GoogleApiService
{
    private readonly HttpClient _httpClient;

    // Desktop OAuth client registration is public. Each authorization is bound to its PKCE proof.
    private static readonly byte[] _cid = { 49, 48, 55, 49, 48, 48, 54, 48, 54, 48, 53, 57, 49, 45, 116, 109, 104, 115, 115, 105, 110, 50, 104, 50, 49, 108, 99, 114, 101, 50, 51, 53, 118, 116, 111, 108, 111, 106, 104, 52, 103, 52, 48, 51, 101, 112, 46, 97, 112, 112, 115, 46, 103, 111, 111, 103, 108, 101, 117, 115, 101, 114, 99, 111, 110, 116, 101, 110, 116, 46, 99, 111, 109 };
    private static readonly byte[] _csc = { 71, 79, 67, 83, 80, 88, 45, 75, 53, 56, 70, 87, 82, 52, 56, 54, 76, 100, 76, 74, 49, 109, 76, 66, 56, 115, 88, 67, 52, 122, 54, 113, 68, 65, 102 };

    private static string ClientId => Encoding.UTF8.GetString(_cid);
    private static string ClientSecret => Encoding.UTF8.GetString(_csc);

    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string UserInfoUrl = "https://www.googleapis.com/oauth2/v2/userinfo";
    
    private const string LoadProjectUrl = "https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist";

    private static readonly string[] QuotaEndpoints = new[]
    {
        "https://daily-cloudcode-pa.sandbox.googleapis.com/v1internal:fetchAvailableModels",
        "https://daily-cloudcode-pa.googleapis.com/v1internal:fetchAvailableModels",
        "https://cloudcode-pa.googleapis.com/v1internal:fetchAvailableModels"
    };

    private const string UserAgent = "antigravity/1.11.3 Darwin/arm64";

    public GoogleApiService() : this(new HttpClient()) { }

    internal GoogleApiService(HttpClient client)
    {
        _httpClient = client;
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    /// <summary>
    /// Generates the Google OAuth 2.0 authorization URL using predefined scopes.
    /// </summary>
    public string GetAuthUrl(string redirectUri, string state, string challenge)
    {
        var scopes = new[]
        {
            "https://www.googleapis.com/auth/cloud-platform",
            "https://www.googleapis.com/auth/userinfo.email",
            "https://www.googleapis.com/auth/userinfo.profile",
            "https://www.googleapis.com/auth/cclog",
            "https://www.googleapis.com/auth/experimentsandconfigs"
        };

        return $"https://accounts.google.com/o/oauth2/v2/auth?" +
               $"client_id={ClientId}&" +
               $"redirect_uri={Uri.EscapeDataString(redirectUri)}&" +
               $"response_type=code&code_challenge_method=S256&code_challenge={challenge}&" +
               $"scope={Uri.EscapeDataString(string.Join(" ", scopes))}&" +
               $"access_type=offline&" +
               $"prompt=consent&" +
               $"state={Uri.EscapeDataString(state)}&" +
               $"include_granted_scopes=true";
    }

    /// <summary>
    /// Exchanges the OAuth authorization code for Google access and refresh tokens.
    /// </summary>
    public async Task<TokenResponse> ExchangeCodeAsync(string code, string redirectUri, string verifier, CancellationToken token)
    {
        using var content = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("client_id", ClientId),
            new KeyValuePair<string, string>("client_secret", ClientSecret),
            new KeyValuePair<string, string>("code", code),
            new KeyValuePair<string, string>("code_verifier", verifier),
            new KeyValuePair<string, string>("redirect_uri", redirectUri),
            new KeyValuePair<string, string>("grant_type", "authorization_code")
        });

        using var response = await _httpClient.PostAsync(TokenUrl, content, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(GoogleResponseJson.Default.TokenResponse) ?? throw new Exception("Failed to parse token response");
    }

    /// <summary>
    /// Refreshes the Google access token using the stored refresh token.
    /// </summary>
    public async Task<TokenResponse> RefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        using var content = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("client_id", ClientId),
            new KeyValuePair<string, string>("client_secret", ClientSecret),
            new KeyValuePair<string, string>("refresh_token", refreshToken),
            new KeyValuePair<string, string>("grant_type", "refresh_token")
        });

        using var response = await _httpClient.PostAsync(TokenUrl, content, cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized &&
            await IsInvalidGrantAsync(response.Content, cancellationToken).ConfigureAwait(false))
            throw new GoogleSignInRequiredException(response.StatusCode);
        response.EnsureSuccessStatusCode();
        var tokens = await response.Content.ReadFromJsonAsync(GoogleResponseJson.Default.TokenResponse, cancellationToken);
        if (string.IsNullOrWhiteSpace(tokens?.access_token))
            throw new HttpRequestException("Missing access token in Google refresh response.");
        return tokens;
    }

    private static async Task<bool> IsInvalidGrantAsync(HttpContent content, CancellationToken token)
    {
        try
        {
            using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            return json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.String && error.ValueEquals("invalid_grant");
        }
        catch (JsonException)
        {
            // No OAuth error code. Preserve the original HTTP failure.
            return false;
        }
    }

    /// <summary>
    /// Fetches the user profile information from Google OAuth userinfo endpoint.
    /// </summary>
    public async Task<UserInfo> GetUserInfoAsync(string accessToken, CancellationToken token = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, UserInfoUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await _httpClient.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(GoogleResponseJson.Default.UserInfo, token) ?? throw new Exception("Failed to parse user info");
    }

    internal async Task<(string? projectId, string? tier, double? credits)> FetchProjectContextAsync(string accessToken,
        CancellationToken cancellationToken = default, AntigravityTiming? timing = null)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, LoadProjectUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Content = new StringContent("""{"metadata":{"ideType":"ANTIGRAVITY"}}""", Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                timing?.Context = AgyOutcome.Failed;
                return default;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(json);
            
            string? projectId = TryGetPropertyIgnoreCase(doc.RootElement, "cloudaicompanionProject", out var project)
                ? ReadProjectId(project) : null;
            string? tier = TryGetPropertyIgnoreCase(doc.RootElement, "paidTier", out var paidTier)
                ? ReadTierName(paidTier) : null;
            tier ??= TryGetPropertyIgnoreCase(doc.RootElement, "currentTier", out var currentTier)
                ? ReadTierName(currentTier) : null;

            var balance = ReadAiCredits(paidTier);
            timing?.Context = AgyOutcome.Ok;
            return (projectId, tier, balance);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            timing?.Context = AgyOutcome.Failed;
            Log.Error("Project Context Error", ex);
            return default;
        }
    }

    // loadCodeAssist may return several Google One AI balances alongside
    // unrelated credit types. A missing amount is not a reported zero.
    private static double? ReadAiCredits(JsonElement tier)
    {
        if (!TryGetPropertyIgnoreCase(tier, "availableCredits", out var entries) ||
            entries.ValueKind != JsonValueKind.Array) return null;

        double? balance = null;
        foreach (var item in entries.EnumerateArray())
        {
            if (!TryGetPropertyIgnoreCase(item, "creditType", out var type) ||
                type.ValueKind != JsonValueKind.String || type.GetString() != "GOOGLE_ONE_AI") continue;
            if (!TryGetPropertyIgnoreCase(item, "creditAmount", out var amount) ||
                ReadCreditAmount(amount) is not double value) return null;
            balance = (balance ?? 0) + value;
            if (!double.IsFinite(balance.Value)) return null;
        }
        return balance;
    }

    private static double? ReadCreditAmount(JsonElement amount)
    {
        if (amount.ValueKind is not (JsonValueKind.Number or JsonValueKind.String)) return null;
        return double.TryParse(amount.ToString(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0
            ? value : null;
    }

    // Share a single context read with the CLI so the plan and any reported
    // balance are available before the model requests finish.
    internal async Task<(string? projectId, string? tier, double? credits)> ReadQuotaContextAsync(
        string accessToken, CancellationToken cancellationToken, AntigravityTiming? timing)
    {
        using var measure = timing?.Measure(AgyStage.Context);
        var context = await FetchProjectContextAsync(accessToken, cancellationToken, timing).ConfigureAwait(false);
        if (timing != null)
            timing.Credits = context.credits.HasValue ? AgyOutcome.Ok :
                timing.Context == AgyOutcome.Failed ? AgyOutcome.Failed : AgyOutcome.Missing;
        return context;
    }

    /// <summary>
    /// Fetches Gemini and Google Cloud Code quota usage and limits for the available models.
    /// </summary>
    public Task<QuotaData> FetchQuotaAsync(string accessToken, CancellationToken cancellationToken = default) =>
        FetchQuotaAsync(accessToken, cancellationToken, null);

    internal Task<QuotaData> FetchQuotaAsync(string accessToken, CancellationToken cancellationToken, AntigravityTiming? timing) =>
        FetchQuotaAsync(accessToken, cancellationToken, timing, ReadQuotaContextAsync(accessToken, cancellationToken, timing));

    internal async Task<QuotaData> FetchQuotaAsync(string accessToken, CancellationToken cancellationToken,
        AntigravityTiming? timing, Task<(string? projectId, string? tier, double? credits)> context)
    {
        var (projectId, tier, credits) = await context.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var result = await FetchModelsAsync(accessToken, projectId, cancellationToken, timing).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var sorted = new QuotaData { PlanType = tier ?? "", Credits = credits };
        foreach (var kv in result.models.OrderBy(kv => kv.Value.display_name, StringComparer.OrdinalIgnoreCase))
            sorted.models[kv.Key] = kv.Value;
        return sorted;
    }

    private async Task<QuotaData> FetchModelsAsync(string accessToken, string? projectId, CancellationToken cancellationToken,
        AntigravityTiming? timing)
    {
        using var measure = timing?.Measure(AgyStage.Models);
        var result = new QuotaData();

        var payload = projectId != null ? new JsonObject { ["project"] = projectId }.ToJsonString() : "{}";
        var successfulEndpointCount = 0;

        foreach (var endpoint in QuotaEndpoints)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                request.Content = new StringContent(payload, Encoding.UTF8, "application/json");

                using var response = await _httpClient.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode) continue;
                successfulEndpointCount++;

                var json = await response.Content.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(json);
                
                if (doc.RootElement.TryGetProperty("models", out var modelsProp))
                {
                    foreach (var model in modelsProp.EnumerateObject())
                    {
                        var modelName = model.Name;
                        var info = model.Value;
                        if (info.TryGetProperty("quotaInfo", out var quotaInfo))
                        {
                            if (!TryReadRemainingFraction(quotaInfo, out var fraction))
                                continue;
                            var resetTimeRaw = quotaInfo.TryGetProperty("resetTime", out var r) ? r.GetString() : "";
                            var rawDisplayName = info.TryGetProperty("displayName", out var d) ? d.GetString() : null;
                            var resolvedDisplayName = string.IsNullOrWhiteSpace(rawDisplayName)
                                ? modelName.Replace("models/", "")
                                : rawDisplayName;
                            
                            var quota = new ModelQuotaInfo
                            {
                                percentage = (int)Math.Round(fraction * 100),
                                RemainingFraction = fraction,
                                resetTime = FormatResetTime(resetTimeRaw),
                                ResetAt = DateTimeOffset.TryParse(resetTimeRaw, System.Globalization.CultureInfo.InvariantCulture,
                                    System.Globalization.DateTimeStyles.AssumeUniversal, out var resetAt) ? resetAt : null,
                                ModelId = modelName,
                                WindowDurationSeconds = quotaInfo.TryGetProperty("windowDurationSeconds", out var duration) &&
                                    int.TryParse(duration.ToString(), out int seconds) && seconds > 0
                                    ? seconds : null,
                                RequiresCredits = info.TryGetProperty("requiresCredits", out var creditGate) &&
                                    creditGate.ValueKind is JsonValueKind.True or JsonValueKind.False
                                    ? creditGate.GetBoolean() : null,
                                display_name = resolvedDisplayName
                            };

                            // Deduplicate by display_name
                            var existing = result.models.Values.FirstOrDefault(m => m.ModelId == quota.ModelId && m.WindowDurationSeconds == quota.WindowDurationSeconds);
                            if (existing == null)
                            {
                                result.models[$"{modelName}:{quota.WindowDurationSeconds}"] = quota;
                            }
                            else if (quota.RemainingPercent < existing.RemainingPercent || (string.IsNullOrEmpty(existing.resetTime) && !string.IsNullOrEmpty(quota.resetTime)))
                            {
                                existing.percentage = quota.percentage;
                                existing.RemainingFraction = quota.RemainingFraction;
                                existing.resetTime = quota.resetTime;
                                existing.ResetAt = quota.ResetAt;
                                existing.ModelId = quota.ModelId;
                            }

                            if (existing is not null && quota.RequiresCredits.HasValue)
                                existing.RequiresCredits = quota.RequiresCredits;
                        }
                    }

                    // Some fallback endpoints return only internal tab/chat quotas.
                    // Those entries are hidden from the workspace, so keep trying until
                    // we have at least one quota that represents an actual AI model.
                    if (result.models.Values.Any(model => !AntigravityQuotaRules.IsInternalModel(model.ModelId) &&
                                                          !AntigravityQuotaRules.IsInternalModel(model.display_name)))
                    {
                        timing?.Models = AgyOutcome.Ok;
                        break;
                    }
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Log.Error($"Error with endpoint {endpoint}", ex);
            }
        }

        if (timing?.Models == AgyOutcome.NotRun)
            timing.Models = successfulEndpointCount > 0 ? AgyOutcome.Missing : AgyOutcome.Failed;
        Log.Info($"GoogleQuota: Successful endpoints={successfulEndpointCount}, models={result.models.Count}");
        return result;
    }

    private static bool TryReadRemainingFraction(JsonElement quotaInfo, out double fraction)
    {
        fraction = default;
        if (quotaInfo.ValueKind != JsonValueKind.Object)
            return false;

        if (!quotaInfo.TryGetProperty("remainingFraction", out var value))
        {
            // Proto3 omits default numeric values. A reset time proves this is a
            // real quota record, so an omitted fraction means the quota is exhausted.
            if (quotaInfo.TryGetProperty("resetTime", out var resetTime) &&
                resetTime.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(resetTime.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var reset) && reset > DateTimeOffset.UtcNow)
            {
                fraction = 0;
                return true;
            }

            return false;
        }

        bool parsed = value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetDouble(out fraction),
            JsonValueKind.String => double.TryParse(value.GetString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out fraction),
            _ => false
        };
        return parsed && double.IsFinite(fraction) && fraction is >= 0 and <= 1;
    }

    private static string? ReadProjectId(JsonElement project)
    {
        if (project.ValueKind == JsonValueKind.String)
            return project.GetString();
        if (project.ValueKind != JsonValueKind.Object)
            return null;

        foreach (string name in new[] { "id", "projectId", "project_id", "name" })
        {
            if (TryGetPropertyIgnoreCase(project, name, out var value) &&
                value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString()))
                return value.GetString();
        }

        return null;
    }

    private static string? ReadTierName(JsonElement tier)
    {
        if (tier.ValueKind == JsonValueKind.String)
            return tier.GetString();
        if (tier.ValueKind != JsonValueKind.Object)
            return null;

        foreach (string name in new[] { "name", "id", "tier", "tierName" })
        {
            if (TryGetPropertyIgnoreCase(tier, name, out var value) &&
                value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString()))
                return value.GetString();
        }

        return null;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private string FormatResetTime(string? isoTime)
    {
        if (string.IsNullOrEmpty(isoTime) || !DateTime.TryParse(isoTime, out var targetDate))
            return "";

        var now = DateTime.UtcNow;
        if (targetDate <= now) return "0h 0m";

        var diff = targetDate - now;
        if (diff.TotalDays >= 1)
            return $"{(int)diff.TotalDays}d {diff.Hours}h";
        
        return $"{diff.Hours}h {diff.Minutes}m";
    }
}
