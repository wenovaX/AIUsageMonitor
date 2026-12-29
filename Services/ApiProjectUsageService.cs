using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIUsageMonitor.Localization;
#if WINDOWS
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;
#endif

namespace AIUsageMonitor.Services;

internal sealed class ApiProjectUsageService
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private readonly string _path = Path.Combine(AppDataPaths.DataDirectory, "api-projects.json");
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    internal List<ApiProjectAccount> Accounts { get; } = [];

    internal async Task LoadAsync()
    {
        if (!File.Exists(_path))
            return;
        var accounts = await JsonFileUtility.ReadAsync<List<ApiProjectAccount>>(_path);
        if (accounts is not null)
            Accounts.AddRange(accounts.Where(account => account.Provider is AiProvider.OpenAiApi or AiProvider.GeminiApi)
                .DistinctBy(account => (account.Provider, account.GeminiKeyFingerprint, account.ProjectId)));
    }

    internal async Task SaveAsync()
    {
        await _writeLock.WaitAsync();
        try { await JsonFileUtility.WriteAsync(_path, Accounts.ToArray()); }
        finally { _writeLock.Release(); }
    }

    // Stage the new list under the same lock as refresh saves. Failed writes
    // leave the live order, references and credentials untouched.
    internal async Task CommitAsync(ApiProjectAccount account, string? credential)
    {
        await _writeLock.WaitAsync();
        try
        {
            int index = Accounts.IndexOf(account);
            var rows = Accounts.ToList();
            if (credential == null) rows.RemoveAt(index);
            else
            {
                var staged = new ApiProjectAccount
                {
                    id = account.id, Provider = account.Provider, ProjectId = account.ProjectId,
                    GeminiKeyFingerprint = account.GeminiKeyFingerprint, ProtectedCredential = credential,
                    Snapshot = account.Snapshot, last_updated = account.last_updated
                };
                if (index < 0) rows.Add(staged);
                else rows[index] = staged;
            }
            await JsonFileUtility.WriteAsync(_path, rows.ToArray());
            if (credential == null) Accounts.RemoveAt(index);
            else
            {
                account.ProtectedCredential = credential;
                if (index < 0) Accounts.Add(account);
            }
        }
        finally { _writeLock.Release(); }
    }

    internal async Task RefreshAsync(ApiProjectAccount account, CancellationToken token)
    {
        var credential = await UnprotectCredentialAsync(account.ProtectedCredential);
        var now = DateTimeOffset.UtcNow;
        var snapshot = account.Provider switch
        {
            AiProvider.OpenAiApi => await ReadOpenAiAsync(account.ProjectId, credential, now, token),
            AiProvider.GeminiApi when account.GeminiKeyFingerprint is not null => await ReadGeminiModelsAsync(credential, token),
            _ => await ReadGeminiAsync(account.ProjectId, credential, now, token)
        };
        token.ThrowIfCancellationRequested();
        account.Snapshot = snapshot;
        account.last_updated = DateTime.Now;
    }

    internal static async Task<string> ProtectCredentialAsync(string value)
    {
#if WINDOWS
        var protector = new DataProtectionProvider("LOCAL=user");
        var encrypted = await protector.ProtectAsync(CryptographicBuffer.ConvertStringToBinary(value, BinaryStringEncoding.Utf8));
        return CryptographicBuffer.EncodeToBase64String(encrypted);
#else
        await Task.CompletedTask;
        throw new PlatformNotSupportedException();
#endif
    }

    internal static async Task<string> UnprotectCredentialAsync(string value)
    {
#if WINDOWS
        try
        {
            var protector = new DataProtectionProvider();
            var plaintext = await protector.UnprotectAsync(CryptographicBuffer.DecodeFromBase64String(value));
            return CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, plaintext);
        }
        catch (Exception)
        {
            throw new UnauthorizedAccessException(LocalizationManager.Text("api_projects.permission"));
        }
#else
        await Task.CompletedTask;
        throw new PlatformNotSupportedException();
#endif
    }

    internal static string FingerprintGeminiKey(string credential) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credential)));

    private static async Task<ApiUsageSnapshot> ReadGeminiModelsAsync(string key, CancellationToken token)
    {
        const string endpoint = "https://generativelanguage.googleapis.com/v1beta/models?pageSize=100";
        var models = new SortedSet<string>(StringComparer.Ordinal);
        var pages = new HashSet<string>(StringComparer.Ordinal);
        string? page = null;
        do
        {
            var url = page is null ? endpoint : $"{endpoint}&pageToken={Uri.EscapeDataString(page)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("x-goog-api-key", key);
            using var response = await Http.SendAsync(request, token);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new UnauthorizedAccessException(LocalizationManager.Text("api_projects.gemini_key_error"));
            response.EnsureSuccessStatusCode();
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException();
            foreach (var model in Items(json.RootElement, "models"))
            {
                if (String(model, "name") is { Length: > 0 } name)
                    models.Add(name.StartsWith("models/", StringComparison.Ordinal) ? name[7..] : name);
            }
            page = String(json.RootElement, "nextPageToken");
            if (!string.IsNullOrEmpty(page) && !pages.Add(page))
                throw new InvalidDataException();
        } while (!string.IsNullOrEmpty(page));

        return new(null, null, null, GeminiModels: [.. models]);
    }

    private static async Task<ApiUsageSnapshot> ReadOpenAiAsync(string projectId, string key, DateTimeOffset now, CancellationToken token)
    {
        var start = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        string query = $"start_time={start.ToUnixTimeSeconds()}&end_time={now.ToUnixTimeSeconds()}&bucket_width=1d&limit=31&project_ids={Uri.EscapeDataString(projectId)}";
        var costTask = ReadOpenAiBucketsAsync("costs", query, key, token);
        var usageTask = ReadOpenAiBucketsAsync("usage/completions", query + "&group_by=model", key, token);
        await Task.WhenAll(costTask, usageTask);
        var costs = await costTask;
        var usage = await usageTask;
        if (costs is null && usage is null)
            throw PermissionRequired();

        var amounts = costs?.Select(row => Property(row, "amount")).ToArray();
        var currencies = amounts?.Select(row => String(row, "currency")).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        decimal? cost = costs is null || currencies is { Length: > 1 }
            ? null : amounts!.Sum(amount => Decimal(amount, "value"));
        var models = usage?.GroupBy(row => String(row, "model") ?? "—")
            .ToDictionary(group => group.Key, group => group.Sum(row => Integer(row, "num_model_requests")));
        return new(cost, currencies?.FirstOrDefault() ?? "USD", models?.Values.Sum(), models,
            Partial: costs is null || usage is null || cost is null);
    }

    private static async Task<List<JsonElement>?> ReadOpenAiBucketsAsync(string endpoint, string query, string key, CancellationToken token)
    {
        var rows = new List<JsonElement>();
        string? page = null;
        var pages = new HashSet<string>(StringComparer.Ordinal);
        do
        {
            string url = $"https://api.openai.com/v1/organization/{endpoint}?{query}";
            if (page is not null)
                url += $"&page={Uri.EscapeDataString(page)}";
            using var document = await GetAsync(url, key, token);
            if (document is null)
                return null;
            var root = document.RootElement;
            foreach (var bucket in Items(root, "data"))
                rows.AddRange(Items(bucket, "results").Select(row => row.Clone()));
            page = Property(root, "has_more").ValueKind == JsonValueKind.True
                ? String(root, "next_page") ?? throw new InvalidDataException() : null;
            if (page is not null && !pages.Add(page))
                throw new InvalidDataException();
        } while (page is not null);
        return rows;
    }

    private static async Task<ApiUsageSnapshot> ReadGeminiAsync(string projectId, string credential, DateTimeOffset now, CancellationToken token)
    {
        const string tokenUrl = "https://oauth2.googleapis.com/token";
        using var document = JsonDocument.Parse(credential);
        var root = document.RootElement;
        string header = Base64Url(Encoding.UTF8.GetBytes("""{"alg":"RS256","typ":"JWT"}"""));
        string claims = Base64Url(Encoding.UTF8.GetBytes(new JsonObject
        {
            ["iss"] = String(root, "client_email"),
            ["scope"] = "https://www.googleapis.com/auth/monitoring.read",
            ["aud"] = tokenUrl,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddMinutes(10).ToUnixTimeSeconds()
        }.ToJsonString()));
        string assertion = $"{header}.{claims}";
        using var rsa = RSA.Create();
        rsa.ImportFromPem(String(root, "private_key") ?? "");
        assertion += "." + Base64Url(rsa.SignData(Encoding.UTF8.GetBytes(assertion), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
            ["assertion"] = assertion
        });
        using var response = await Http.PostAsync(tokenUrl, form, token);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw PermissionRequired();
        response.EnsureSuccessStatusCode();
        using var oauth = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
        string access = String(oauth.RootElement, "access_token") ?? throw PermissionRequired();

        const string filter = """
            metric.type = "serviceruntime.googleapis.com/api/request_count" AND resource.type = "consumed_api" AND resource.labels.service = "generativelanguage.googleapis.com"
            """;
        string start = Uri.EscapeDataString(now.AddHours(-24).ToString("O", CultureInfo.InvariantCulture));
        string end = Uri.EscapeDataString(now.ToString("O", CultureInfo.InvariantCulture));
        string baseUrl = $"https://monitoring.googleapis.com/v3/projects/{Uri.EscapeDataString(projectId)}/timeSeries?filter={Uri.EscapeDataString(filter)}&interval.startTime={start}&interval.endTime={end}&view=FULL";
        long requests = 0;
        string? page = null;
        var pages = new HashSet<string>(StringComparer.Ordinal);
        do
        {
            string url = page is null ? baseUrl : $"{baseUrl}&pageToken={Uri.EscapeDataString(page)}";
            using var metrics = await GetAsync(url, access, token) ?? throw PermissionRequired();
            foreach (var series in Items(metrics.RootElement, "timeSeries"))
                foreach (var point in Items(series, "points"))
                    requests += Integer(Property(point, "value"), "int64Value");
            if (Items(metrics.RootElement, "executionErrors").Any())
                throw new InvalidDataException();
            page = String(metrics.RootElement, "nextPageToken");
            if (!string.IsNullOrEmpty(page) && !pages.Add(page))
                throw new InvalidDataException();
        } while (!string.IsNullOrEmpty(page));
        return new(null, null, requests);
    }

    private static async Task<JsonDocument?> GetAsync(string url, string key, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await Http.SendAsync(request, token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return null;
        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
    }

    private static UnauthorizedAccessException PermissionRequired() =>
        new(LocalizationManager.Text("api_projects.permission"));

    private static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) ? property : default;

    private static string? String(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.String } property ? property.GetString() : null;

    private static IEnumerable<JsonElement> Items(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.Array } property ? property.EnumerateArray() : [];

    private static long Integer(JsonElement value, string name)
    {
        var property = Property(value, name);
        return property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out long number)
            ? number : long.TryParse(String(value, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out number) ? number : 0;
    }

    private static decimal Decimal(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.Number } property && property.TryGetDecimal(out decimal number) ? number : 0;

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
