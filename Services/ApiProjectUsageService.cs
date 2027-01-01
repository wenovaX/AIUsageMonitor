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
    internal const string FileName = "api-projects.json";
    private readonly string _path = Path.Combine(AppDataPaths.DataDirectory, FileName);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private string? _revision;
    private bool _readFailed;
    internal List<ApiProjectAccount> Accounts { get; } = [];

    internal async Task LoadAsync()
    {
        _readFailed = true;
        var json = await ReadSourceAsync(_path);
        var rows = json == null ? [] : ParseChecked(json);
        Accounts.Clear();
        Accounts.AddRange(rows);
        _revision = Revision(json);
        _readFailed = false;
    }

    private static async Task<string?> ReadSourceAsync(string path)
    {
        if (new FileInfo(path).LinkTarget != null) throw new InvalidDataException();
        try { return await AccountFileReader.ReadTextAsync(path).ConfigureAwait(false); }
        catch (FileNotFoundException) { return null; }
    }

    // Cleanup runs before startup load. Both must agree on who owns each CLI home.
    internal static async Task<ApiProjectAccount[]> ReadCheckedAsync(string path) =>
        ParseChecked(await ReadSourceAsync(path).ConfigureAwait(false) ?? throw new InvalidDataException());

    private static ApiProjectAccount[] ParseChecked(string json)
    {
        var rows = JsonFileUtility.Deserialize<ApiProjectAccount[]>(json) ?? throw new InvalidDataException();
        ValidateOwners(rows);
        return rows;
    }

    private static void ValidateOwners(ApiProjectAccount[] rows)
    {
        var seen = new HashSet<(AiProvider, Guid)>();
        foreach (var row in rows)
            if (row == null || row.Provider is not (AiProvider.GeminiApi or AiProvider.OpenAiApi) ||
                !Guid.TryParseExact(row.id, "N", out var id) || id == Guid.Empty || !seen.Add((row.Provider, id)))
                throw new InvalidDataException();
    }

    private static string? Revision(string? json) =>
        json == null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

    private async Task WriteCheckedAsync(ApiProjectAccount[] rows)
    {
        // Do not replace a damaged, removed or externally updated list with stale credentials.
        if (_readFailed || Revision(await ReadSourceAsync(_path)) != _revision)
            throw new InvalidDataException();
        ValidateOwners(rows);
        string? next = null;
        await JsonFileUtility.WriteAsync(_path, rows, verify: (_, json) => next = Revision(json));
        _revision = next;
    }

    internal async Task SaveAsync()
    {
        await _writeLock.WaitAsync();
        try { await WriteCheckedAsync(Accounts.ToArray()); }
        finally { _writeLock.Release(); }
    }

#if WINDOWS_PROJECTS
    internal static Task RequireIdleAsync(ProjectOwner owner) => Task.Run(() =>
    {
        if (owner.Provider == AiProvider.OpenAiApi) OpenAiTerminal.RequireIdle(owner.AccountId);
        else if (owner.Provider == AiProvider.GeminiApi) GeminiTerminal.RequireIdle(owner.AccountId);
        else throw new InvalidDataException();
    });
#endif

    // Stage the new list under the same lock as refresh saves. Failed writes
    // leave the live order, references and credentials untouched.
    internal async Task CommitAsync(ApiProjectAccount account, string? credential)
    {
        await _writeLock.WaitAsync();
        try
        {
            int index = Accounts.IndexOf(account);
#if WINDOWS_PROJECTS
            if (index >= 0 && account.TerminalOwner is { } owner)
                await RequireIdleAsync(owner);
#endif
            var rows = Accounts.ToList();
            if (credential == null) rows.RemoveAt(index);
            else
            {
                var staged = new ApiProjectAccount
                {
                    id = account.id, Provider = account.Provider, ProjectId = account.ProjectId,
                    GeminiKeyFingerprint = account.GeminiKeyFingerprint, OpenAiKeyFingerprint = account.OpenAiKeyFingerprint,
                    ProtectedCredential = credential,
                    Snapshot = account.Snapshot, last_updated = account.last_updated
                };
                if (index < 0) rows.Add(staged);
                else rows[index] = staged;
            }
            await WriteCheckedAsync(rows.ToArray());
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
        // Never fall back to organization endpoints for a key-only account, even
        // when metadata is missing or a credential does not match its fingerprint.
        bool serviceAccount = account is { Provider: AiProvider.GeminiApi, GeminiKeyFingerprint: null,
            OpenAiKeyFingerprint: null };
        // Old Google service accounts contain JSON. Only the dedicated parser
        // below may use it. It can never become a clipboard or terminal key.
        var credential = serviceAccount ? await UnprotectCredentialAsync(account.ProtectedCredential)
            : await ReadKeyAsync(account);
        var now = DateTimeOffset.UtcNow;
        var snapshot = account.Provider switch
        {
            AiProvider.OpenAiApi when account.IsOpenAiKey => await ReadOpenAiModelsAsync(credential, token),
            AiProvider.OpenAiApi when account.GeminiKeyFingerprint == null && IsValidOpenAiProjectId(account.ProjectId)
                => await ReadOpenAiAsync(account.ProjectId, credential, now, token),
            AiProvider.GeminiApi when account.GeminiKeyFingerprint is not null => await ReadGeminiModelsAsync(credential, token),
            AiProvider.GeminiApi when serviceAccount => await ReadGeminiAsync(account.ProjectId, credential, now, token),
            _ => throw new InvalidDataException()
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

    internal static string FingerprintOpenAiKey(string credential) => FingerprintGeminiKey(credential);

    internal static bool IsValidOpenAiProjectId(string? projectId) =>
        projectId is not null && System.Text.RegularExpressions.Regex.IsMatch(projectId, @"\Aproj_[A-Za-z0-9_-]+\z");

    internal static bool IsValidOpenAiKey(string? key) => ApiProjectAccount.IsRegularOpenAiKey(key);

    internal static bool MatchesOpenAiKey(ApiProjectAccount account, string key) =>
        account.IsOpenAiKey && account.ProjectId == "" && account.GeminiKeyFingerprint == null &&
        IsValidOpenAiKey(key) && string.Equals(account.OpenAiKeyFingerprint, FingerprintOpenAiKey(key), StringComparison.Ordinal);

    internal static bool MatchesKey(ApiProjectAccount account, string key) => account.Provider switch
    {
        AiProvider.OpenAiApi when account.IsOpenAiKey => MatchesOpenAiKey(account, key),
        AiProvider.OpenAiApi => account.GeminiKeyFingerprint == null && IsValidOpenAiProjectId(account.ProjectId)
            && ApiProjectAccount.IsAdminKey(key),
        AiProvider.GeminiApi => account.OpenAiKeyFingerprint == null && account.GeminiKeyFingerprint != null
            && ApiProjectAccount.IsGeminiKey(key) && account.GeminiKeyFingerprint == FingerprintGeminiKey(key),
        _ => false
    };

    internal static async Task<string> ReadKeyAsync(ApiProjectAccount account)
    {
        var key = await UnprotectCredentialAsync(account.ProtectedCredential);
        if (!MatchesKey(account, key))
            throw new UnauthorizedAccessException(LocalizationManager.Text("api_projects.key_mismatch"));
        return key;
    }

    internal static async Task VerifyAdminAsync(string project, string key, CancellationToken token)
    {
        if (!IsValidOpenAiProjectId(project) || !ApiProjectAccount.IsAdminKey(key)) throw new InvalidDataException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        await ReadOpenAiAsync(project, key, DateTimeOffset.UtcNow, timeout.Token);
    }

    private static UnauthorizedAccessException OpenAiKeyError() =>
        new(LocalizationManager.Text("api_projects.openai_key_error"));

    private static async Task<ApiUsageSnapshot> ReadOpenAiModelsAsync(string key, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.openai.com/v1/models");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw OpenAiKeyError();
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, token);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
        return ParseOpenAiModels(json.RootElement);
    }

    internal static ApiUsageSnapshot ParseOpenAiModels(JsonElement root)
    {
        var rows = Property(root, "data");
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 4096)
            throw new InvalidDataException();
        var models = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.EnumerateArray())
        {
            if (String(row, "id") is not { Length: > 0 and <= 256 } id || id.Any(char.IsControl))
                throw new InvalidDataException();
            models.Add(id);
        }
        return new(null, null, null, OpenAiModels: [.. models]);
    }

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
            rows.AddRange(ParseOpenAiBuckets(root));
            page = Property(root, "has_more").ValueKind == JsonValueKind.True
                ? String(root, "next_page") ?? throw new InvalidDataException() : null;
            if (page is not null && !pages.Add(page))
                throw new InvalidDataException();
        } while (page is not null);
        return rows;
    }

    // An empty usage period is valid. An invalid envelope cannot authorize key replacement.
    internal static IEnumerable<JsonElement> ParseOpenAiBuckets(JsonElement root)
    {
        if (Property(root, "data") is not { ValueKind: JsonValueKind.Array } buckets)
            throw new InvalidDataException();
        foreach (var bucket in buckets.EnumerateArray())
        {
            if (Property(bucket, "results") is not { ValueKind: JsonValueKind.Array } results)
                throw new InvalidDataException();
            foreach (var row in results.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
                yield return row.Clone();
            }
        }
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
