using System.Text.Json.Serialization;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

internal sealed record ApiCardMetrics(string Label, string Value, string SecondaryLabel, string SecondaryValue,
    string? CardLabel = null);
internal sealed record ApiUsageSnapshot(decimal? Cost, string? Currency, long? Requests,
    Dictionary<string, long>? Models = null, bool Partial = false, string[]? GeminiModels = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? OpenAiModels = null);

internal sealed class ApiProjectAccount : IRefreshableAccount
{
    private static bool KeyWithPrefix(string? key, string prefix) =>
        key is { Length: <= 1024 } && key.Length > prefix.Length &&
        key.StartsWith(prefix, StringComparison.Ordinal) &&
        key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || prefix == "AQ." && c is '.' or '=');

    internal static bool IsRegularOpenAiKey(string? key) =>
        KeyWithPrefix(key, "sk-") && !key!.StartsWith("sk-admin", StringComparison.OrdinalIgnoreCase) &&
        !key.StartsWith("sk-ant-", StringComparison.OrdinalIgnoreCase);

    internal static bool IsAdminKey(string? key) => KeyWithPrefix(key, "sk-admin-");
    internal static bool IsGeminiKey(string? key) => KeyWithPrefix(key, "AIza") || KeyWithPrefix(key, "AQ.");

    [JsonRequired] public string id { get; init; } = Guid.NewGuid().ToString("N");
    [JsonRequired] public AiProvider Provider { get; init; }
    public string ProjectId { get; init; } = "";
    public string? GeminiKeyFingerprint { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OpenAiKeyFingerprint { get; init; }
    [JsonIgnore] public bool IsOpenAiKey => Provider == AiProvider.OpenAiApi && OpenAiKeyFingerprint is not null;
#if WINDOWS_PROJECTS
    internal ProjectOwner? TerminalOwner =>
        IsOpenAiKey || (Provider == AiProvider.GeminiApi && GeminiKeyFingerprint is not null)
            ? ProjectOwner.ForAccount(Provider, id) : null;
#endif
    public string ProtectedCredential { get; set; } = "";
    public ApiUsageSnapshot? Snapshot { get; set; }
    public DateTime? last_updated { get; set; }
    [JsonIgnore] public bool IsRefreshing { get; set; }
    [JsonIgnore] public bool IsRefreshQueued { get; set; }

    // The refresh queue writes the read status. A separate writer owns the
    // shared file's error until it has actually committed another snapshot.
    internal bool SaveFailed { get; set; }
    private bool _refreshFailed;
    [JsonIgnore] public bool HasError { get => _refreshFailed || SaveFailed; set => _refreshFailed = value; }
    [JsonIgnore] public string LastErrorMessage
    {
        get => SaveFailed && !_refreshFailed ? LocalizationManager.Text("api_projects.save_error") : field;
        set;
    } = "";
}
