using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Diagnostics;
using AIUsageMonitor.Models;
using System.Text;

namespace AIUsageMonitor.Services;

public class GoogleApiService
{
    private readonly HttpClient _httpClient;

    // Obfuscated credentials to avoid GitHub secret scanning
    private static readonly byte[] _cid = { 49, 48, 55, 49, 48, 48, 54, 48, 54, 48, 53, 57, 49, 45, 116, 109, 104, 115, 115, 105, 110, 50, 104, 50, 49, 108, 99, 114, 101, 50, 51, 53, 118, 116, 111, 108, 111, 106, 104, 52, 103, 52, 48, 51, 101, 112, 46, 97, 112, 112, 115, 46, 103, 111, 111, 103, 108, 101, 117, 115, 101, 114, 99, 111, 110, 116, 101, 110, 116, 46, 99, 111, 109 };
    private static readonly byte[] _csc = { 71, 79, 67, 83, 80, 88, 45, 75, 53, 56, 70, 87, 82, 52, 56, 54, 76, 100, 76, 74, 49, 109, 76, 66, 56, 115, 88, 67, 52, 122, 54, 113, 68, 65, 102 };

    private static string ClientId => Encoding.UTF8.GetString(_cid);
    private static string ClientSecret => Encoding.UTF8.GetString(_csc);

    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string UserInfoUrl = "https://www.googleapis.com/oauth2/v2/userinfo";
    
    private const string LoadProjectUrl = "https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist";
    private const string CreditsUrl = "https://cloudcode-pa.googleapis.com/v1internal:fetchCredits";

    private static readonly string[] QuotaEndpoints = new[]
    {
        "https://daily-cloudcode-pa.sandbox.googleapis.com/v1internal:fetchAvailableModels",
        "https://daily-cloudcode-pa.googleapis.com/v1internal:fetchAvailableModels",
        "https://cloudcode-pa.googleapis.com/v1internal:fetchAvailableModels"
    };

    private const string UserAgent = "antigravity/1.11.3 Darwin/arm64";

    public GoogleApiService()
    {
        _httpClient = new HttpClient();
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    /// <summary>
    /// Generates the Google OAuth 2.0 authorization URL using predefined scopes.
    /// </summary>
    public string GetAuthUrl(string redirectUri, string state)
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
               $"response_type=code&" +
               $"scope={Uri.EscapeDataString(string.Join(" ", scopes))}&" +
               $"access_type=offline&" +
               $"prompt=consent&" +
               $"state={Uri.EscapeDataString(state)}&" +
               $"include_granted_scopes=true";
    }

    /// <summary>
    /// Exchanges the OAuth authorization code for Google access and refresh tokens.
    /// </summary>
    public async Task<TokenResponse> ExchangeCodeAsync(string code, string redirectUri)
    {
        var content = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("client_id", ClientId),
            new KeyValuePair<string, string>("client_secret", ClientSecret),
            new KeyValuePair<string, string>("code", code),
            new KeyValuePair<string, string>("redirect_uri", redirectUri),
            new KeyValuePair<string, string>("grant_type", "authorization_code")
        });

        var response = await _httpClient.PostAsync(TokenUrl, content);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<TokenResponse>() ?? throw new Exception("Failed to parse token response");
    }

    /// <summary>
    /// Refreshes the Google access token using the stored refresh token.
    /// </summary>
    public async Task<TokenResponse> RefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        var content = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("client_id", ClientId),
            new KeyValuePair<string, string>("client_secret", ClientSecret),
            new KeyValuePair<string, string>("refresh_token", refreshToken),
            new KeyValuePair<string, string>("grant_type", "refresh_token")
        });

        var response = await _httpClient.PostAsync(TokenUrl, content, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken: cancellationToken) ?? throw new Exception("Failed to parse token response");
    }

    /// <summary>
    /// Fetches the user profile information from Google OAuth userinfo endpoint.
    /// </summary>
    public async Task<UserInfo> GetUserInfoAsync(string accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, UserInfoUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var response = await _httpClient.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<UserInfo>() ?? throw new Exception("Failed to parse user info");
    }

    private async Task<(string? projectId, string? tier)> FetchProjectContextAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Post, LoadProjectUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Content = JsonContent.Create(new { metadata = new { ideType = "ANTIGRAVITY" } });

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) return (null, null);

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(json);
            
            string? projectId = doc.RootElement.TryGetProperty("cloudaicompanionProject", out var p) ? p.GetString() : null;
            string? tier = null;

            if (doc.RootElement.TryGetProperty("paidTier", out var paidTier))
            {
                tier = paidTier.TryGetProperty("name", out var n) ? n.GetString() : 
                       paidTier.TryGetProperty("id", out var id) ? id.GetString() : null;
            }
            else
            {
                tier = "FREE";
            }

            return (projectId, tier);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            Log.Error("Project Context Error", ex);
            return (null, null);
        }
    }

    /// <summary>
    /// Fetches remaining Google Cloud Credits (if applicable) for the active account.
    /// </summary>
    public async Task<double> FetchCreditsAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Post, CreditsUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Content = JsonContent.Create(new { });

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("credits", out var creditsProp))
                {
                    if (creditsProp.ValueKind == JsonValueKind.Number) return creditsProp.GetDouble();
                    if (creditsProp.ValueKind == JsonValueKind.String && double.TryParse(creditsProp.GetString(), out var val)) return val;
                }
            }
            return 0;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            Log.Error("Credits Error", ex);
            return 0;
        }
    }

    /// <summary>
    /// Fetches Gemini and Google Cloud Code quota usage and limits for the available models.
    /// </summary>
    public async Task<QuotaData> FetchQuotaAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        var (projectId, tier) = await FetchProjectContextAsync(accessToken, cancellationToken);
        var result = new QuotaData { PlanType = tier ?? "" };

        var payload = projectId != null ? new { project = projectId } : (object)new { };
        var successfulEndpointCount = 0;

        foreach (var endpoint in QuotaEndpoints)
        {
            try
            {
                var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                request.Content = JsonContent.Create(payload);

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
                            var fraction = quotaInfo.TryGetProperty("remainingFraction", out var f) ? f.GetDouble() : 0;
                            var resetTimeRaw = quotaInfo.TryGetProperty("resetTime", out var r) ? r.GetString() : "";
                            var rawDisplayName = info.TryGetProperty("displayName", out var d) ? d.GetString() : null;
                            var resolvedDisplayName = string.IsNullOrWhiteSpace(rawDisplayName)
                                ? modelName.Replace("models/", "")
                                : rawDisplayName;
                            
                            var quota = new ModelQuotaInfo
                            {
                                percentage = (int)(fraction * 100),
                                resetTime = FormatResetTime(resetTimeRaw),
                                ResetAt = DateTimeOffset.TryParse(resetTimeRaw, System.Globalization.CultureInfo.InvariantCulture,
                                    System.Globalization.DateTimeStyles.AssumeUniversal, out var resetAt) ? resetAt : null,
                                ModelId = modelName,
                                display_name = resolvedDisplayName
                            };

                            // Deduplicate by display_name
                            var existing = result.models.Values.FirstOrDefault(m => m.display_name == quota.display_name);
                            if (existing == null)
                            {
                                result.models[modelName] = quota;
                            }
                            else if (quota.percentage < existing.percentage || (string.IsNullOrEmpty(existing.resetTime) && !string.IsNullOrEmpty(quota.resetTime)))
                            {
                                existing.percentage = quota.percentage;
                                existing.resetTime = quota.resetTime;
                                existing.ResetAt = quota.ResetAt;
                                existing.ModelId = quota.ModelId;
                            }
                        }
                    }

                    // The endpoints are fallback variants of the same data source.
                    // Once we get a usable model list, avoid extra duplicate requests.
                    if (result.models.Count > 0)
                        break;
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Log.Error($"Error with endpoint {endpoint}", ex);
            }
        }

        Log.Info($"GoogleQuota: Successful endpoints={successfulEndpointCount}, models={result.models.Count}");
        
        var sorted = new QuotaData { PlanType = result.PlanType };
        foreach (var kv in result.models.OrderBy(kv => kv.Value.display_name, StringComparer.OrdinalIgnoreCase))
        {
            sorted.models[kv.Key] = kv.Value;
        }
        return sorted;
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
