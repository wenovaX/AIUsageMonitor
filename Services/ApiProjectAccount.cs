using System.Text.Json.Serialization;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

internal sealed record ApiCardMetrics(string Label, string Value, string SecondaryLabel, string SecondaryValue,
    string? CardLabel = null);
internal sealed record ApiUsageSnapshot(decimal? Cost, string? Currency, long? Requests,
    Dictionary<string, long>? Models = null, bool Partial = false, string[]? GeminiModels = null);

internal sealed class ApiProjectAccount : IRefreshableAccount
{
    public string id { get; init; } = Guid.NewGuid().ToString("N");
    public AiProvider Provider { get; init; }
    public string ProjectId { get; init; } = "";
    public string? GeminiKeyFingerprint { get; init; }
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
