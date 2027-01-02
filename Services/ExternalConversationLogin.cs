using System.Text.Json;

namespace AIUsageMonitor.Services;

// Compare immutable identity fields only. The CLI authenticates the browser login.
internal sealed record ExternalLogin(string Account, string? User)
{
    public override string ToString() => nameof(ExternalLogin);

#if WINDOWS_PROJECTS || MAC_PERSONAL
    internal bool Matches(IndexedConversation row) =>
        User != null && row.CreatorAccount == Account && row.CreatorUser == User;
#endif

    internal static ExternalLogin? TryCodexProfile(Guid id, string email)
    {
        try { return TryCodex(LocalAppData.CheckedProfileDirectory(id), email); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static ExternalLogin? TryCodex(string home, string? expectedEmail = null)
    {
        try { return Codex(home, expectedEmail); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or FormatException or ArgumentException or JsonException or InvalidOperationException) { return null; }
    }

    // Read only identity claims. Only the original CLI authenticates, never
    // copy a credential or use the registered profile against the external DB.
    internal static ExternalLogin Codex(string home, string? expectedEmail = null)
    {
        var file = new FileInfo(Path.Combine(home, "auth.json"));
        if (!file.Exists || file.Length > 256 * 1024 || file.LinkTarget != null ||
            file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var json = JsonDocument.Parse(stream);
        static string Required(JsonElement obj, string property) =>
            obj.TryGetProperty(property, out var raw) && raw.GetString() is { Length: > 0 } value
                ? value : throw new InvalidDataException();
        if (json.RootElement.TryGetProperty("auth_mode", out var mode) && mode.GetString() is not (null or "chatgpt") ||
            json.RootElement.TryGetProperty("OPENAI_API_KEY", out var key) && !string.IsNullOrEmpty(key.GetString()) ||
            !json.RootElement.TryGetProperty("tokens", out var tokens)) throw new InvalidDataException();
        string account = Required(tokens, "account_id");
        var segments = Required(tokens, "id_token").Split('.', 3);
        if (segments.Length != 3 || segments[0].Length == 0 || segments[2].Length == 0 ||
            segments[2].Contains('.')) throw new InvalidDataException();
        using var payload = JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(segments[1]));
        if (expectedEmail != null &&
            !expectedEmail.Equals(Required(payload.RootElement, "email"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        if (!payload.RootElement.TryGetProperty("https://api.openai.com/auth", out var claims) ||
            Required(claims, "chatgpt_account_id") != account) throw new InvalidDataException();
        var user = claims.TryGetProperty("chatgpt_user_id", out var value) ? value.GetString() : Required(claims, "user_id");
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(account)) throw new InvalidDataException();
        return new(account, user);
    }
}
