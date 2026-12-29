using System.Text.Json;

namespace AIUsageMonitor.Services;

public readonly record struct LegacyAccountTokens(string? AccessToken, string? RefreshToken);

public static class LegacyAccountTokenReader
{
    // Read the credentials from the exact row that owns them, even when a
    // legacy backup omits the ID and the model generates one on load.
    internal static LegacyAccountTokens Read(JsonElement row) =>
        new(GetStringProperty(row, "access_token"), GetStringProperty(row, "refresh_token"));

    private static string? GetStringProperty(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
}
