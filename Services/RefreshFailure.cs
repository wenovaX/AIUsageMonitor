using System.Net;
using AIUsageMonitor.Localization;

namespace AIUsageMonitor.Services;

// Keep the HTTP exception contract for optional Google metadata on Mac. Never
// retain the response body or error_description, which can identify a user.
internal sealed class GoogleSignInRequiredException(HttpStatusCode? status = null)
    : HttpRequestException("Google sign-in required.", null, status);

internal sealed class CodexCliAuthenticationException(string messageKey) : CodexCliException(messageKey);

internal class CodexCliException(string messageKey)
    : InvalidOperationException(LocalizationManager.Text(messageKey))
{
    internal string MessageKey { get; } = messageKey;
}

internal sealed class QuotaUnavailableException(string message) : InvalidOperationException(message);

internal static class RefreshFailure
{
    // Store only a resource key on subscription rows, so switching languages
    // cannot change the action offered or expose an exception in the dialog.
    internal static string MessageKey(Exception? error, bool codex) => error switch
    {
        null => string.Empty,
        GoogleSignInRequiredException => "errors.authentication_expired_detail",
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } when codex
            => "errors.authentication_expired_detail",
        CodexCliException cli => cli.MessageKey,
        TimeoutException when codex => "errors.codex_cli_timeout",
        HttpRequestException => "errors.api_server_detail",
        QuotaUnavailableException or InvalidDataException => "errors.stale_cache_detail",
#if MACCATALYST
        InvalidOperationException when !codex => "errors.agy_refresh",
#endif
        _ => "workspace.quota_unavailable"
    };

    internal static (string Title, string Description, bool Reconnect) Describe(string key, string provider)
    {
        var (title, detail, reconnect) = key switch
        {
            "errors.authentication_expired_detail" or "errors.codex_cli_signed_out" or "errors.codex_cli_wrong_account"
                => ("errors.authentication_expired_title", key, true),
            "errors.api_server_detail" => ("errors.api_server_title", key, false),
            "errors.stale_cache_detail" => ("errors.stale_cache_title", key, false),
            "errors.agy_refresh" or "errors.codex_cli_timeout" or "errors.codex_cli_missing"
                or "errors.codex_cli_missing_mac" or "errors.codex_cli_command"
                => ("errors.update_failed_title", key, false),
            _ => ("errors.update_failed_title", "workspace.quota_unavailable", false)
        };
        return (LocalizationManager.Text(title), detail == "errors.authentication_expired_detail"
            ? LocalizationManager.Format(detail, provider) : LocalizationManager.Text(detail), reconnect);
    }
}
