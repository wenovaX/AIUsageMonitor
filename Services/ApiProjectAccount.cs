using System.Text.Json.Serialization;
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
    [JsonIgnore] public bool HasError { get; set; }
    [JsonIgnore] public string LastErrorMessage { get; set; } = "";
}
