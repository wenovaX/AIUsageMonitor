using AIUsageMonitor.Models;
using AIUsageMonitor.Localization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIUsageMonitor.Services;

public class NotificationService
{
    private const string FileName = "notification_settings.json";
    private readonly string _filePath;
    private readonly HttpClient _httpClient;
    private bool _loadFailed;

    internal static bool IsWebhook(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Host == "hooks.slack.com" &&
        uri.AbsolutePath.StartsWith("/services/", StringComparison.Ordinal) &&
        uri.Query.Length == 0 && uri.Fragment.Length == 0;
    private string _lastDigestHash = string.Empty;
    public NotificationSettings Settings { get; private set; } = new();

    public NotificationService() : this(new HttpClientHandler { AllowAutoRedirect = false }) { }

    internal NotificationService(HttpMessageHandler handler)
    {
        _httpClient = new HttpClient(handler);
        _filePath = AppDataPaths.GetDataFilePath(FileName, FileSystem.AppDataDirectory);
        LoadSettings();
        
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Settings.EnableBackgroundRefresh) or nameof(Settings.RefreshIntervalMinutes)
                or nameof(Settings.MaxConcurrentRefreshes) or nameof(Settings.LanguageCode) or nameof(Settings.ThemeCode)
                or nameof(Settings.EnableSlackNotifications) or nameof(Settings.SlackWebhookUrl)
                or nameof(Settings.EnableScheduledAlerts) or nameof(Settings.SlackBotToken) or nameof(Settings.SlackChannelId)
#if MACCATALYST
                or nameof(Settings.HideDockOnClose)
#endif
                ) QueueSave();
        };
    }

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var json = JsonFileUtility.ReadText(_filePath);
                Settings = JsonFileUtility.Deserialize<NotificationSettings>(json) ?? throw new InvalidDataException();
                using var document = JsonDocument.Parse(json);
                bool Legacy(string property) =>
                    document.RootElement.TryGetProperty(property, out var item) &&
                    item.GetString() is { Length: > 0 } value &&
                    !value.StartsWith(ProtectedSecret.Prefix, StringComparison.Ordinal);
                if (Legacy(nameof(Settings.SlackWebhookUrl)) || Legacy(nameof(Settings.SlackBotToken)))
                    QueueSave();
            }
        }
        catch (Exception ex)
        {
            _loadFailed = true;
            Log.Error($"Failed to load notification settings: {ex.GetType().Name}");
        }
    }

    private readonly object _saveGate = new();
    private NotificationSettings? _pending;
    private Task<bool>? _writer;
    private bool _saveWarning;
    internal event Action? SaveFailed;

    private void QueueSave()
    {
        lock (_saveGate)
        {
            if (!_loadFailed)
            {
                _pending = Settings.Snapshot();
                _writer ??= Task.Run(WritePendingAsync);
                return;
            }
            if (_saveWarning) return;
            _saveWarning = true;
        }
        SaveFailed?.Invoke();
    }

    internal Task<bool> FlushAsync()
    {
        lock (_saveGate)
        {
            if (_pending != null) _writer ??= Task.Run(WritePendingAsync);
            return _writer ?? Task.FromResult(!_saveWarning);
        }
    }

    private async Task<bool> WritePendingAsync()
    {
        int failures = 0;
        while (true)
        {
            await Task.Delay(80 << failures).ConfigureAwait(false);
            NotificationSettings snapshot;
            lock (_saveGate) snapshot = _pending!;
            bool saved = false;
            try
            {
                await JsonFileUtility.WriteAsync(_filePath, snapshot).ConfigureAwait(false);
                saved = true;
            }
            catch (Exception ex) { Log.Error($"Failed to save notification settings: {ex.GetType().Name}"); }
            lock (_saveGate)
            {
                // A concurrent edit supersedes every older snapshot, including a failed one.
                if (!ReferenceEquals(snapshot, _pending))
                {
                    failures = 0;
                    continue;
                }
                if (!saved && ++failures < 3) continue;
                _writer = null;
                if (saved)
                {
                    _pending = null;
                    _saveWarning = false;
                    return true;
                }
                // Retain the latest snapshot for the next edit or explicit flush.
                if (_saveWarning) return false;
                _saveWarning = true;
            }
            SaveFailed?.Invoke();
            return false;
        }
    }

    /// <summary>
    /// Gathers available accounts and sends them in a digest form to Slack.
    /// Deduplicates by ignoring consecutive duplicate content.
    /// </summary>
    public async Task SendAccountDigestAsync(List<AccountDigestEntry> entries)
    {
        if (!Settings.EnableSlackNotifications || string.IsNullOrWhiteSpace(Settings.SlackWebhookUrl))
            return;

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var available = entries.Where(e => e.IsAvailable && (e.ResetAt == 0 || e.ResetAt > now)).ToList();
        if (available.Count == 0)
            return;

        // Hash-based duplicate prevention: skip if resetAt combination is identical
        var digestKey = string.Join("|", available.Select(e => $"{e.Provider}_{e.AccountName}_{e.ResetAt}"));
        var digestHash = digestKey.GetHashCode().ToString();
        if (digestHash == _lastDigestHash)
            return;

        // 메시지 구성
        var lines = new List<string> { $"*[{AppBrand.Name}] Available Accounts*" };
        foreach (var group in available.GroupBy(e => e.Provider))
        {
            lines.Add($"\n📌 *{group.Key}*");
            foreach (var entry in group)
            {
                string reset = entry.ResetAt > 0 ? $" (resets {entry.ResetTimeFormatted})" : "";
                lines.Add($"  • {entry.AccountName} — {entry.UsagePercent}% used{reset}");
            }
        }

        if (await SendSlackMessageAsync("Available Accounts Digest", string.Join("\n", lines)))
            _lastDigestHash = digestHash;
    }

    /// <summary>
    /// Sends a test notification to the configured Slack Webhook URL to verify integration.
    /// </summary>
    public async Task SendTestAsync()
    {
        if (string.IsNullOrWhiteSpace(Settings.SlackWebhookUrl))
        {
            Settings.SlackStatus = LocalizationManager.Text("notifications.webhook_empty");
            Settings.SlackStatusTone = NotificationTone.Warning;
            return;
        }

        if (!IsWebhook(Settings.SlackWebhookUrl))
        {
            Settings.SlackStatus = LocalizationManager.Text("notifications.webhook_invalid");
            Settings.SlackStatusTone = NotificationTone.Warning;
            return;
        }

        Settings.SlackStatus = LocalizationManager.Text("notifications.sending");
        Settings.SlackStatusTone = NotificationTone.Info;
        await SendSlackMessageAsync($"{AppBrand.Name} Test", "✅ Slack integration is working! You will receive alerts here.");
    }

    private async Task<bool> SendSlackMessageAsync(string title, string message)
    {
        try
        {
            var endpoint = Settings.SlackWebhookUrl;
            if (!IsWebhook(endpoint))
            {
                Settings.SlackStatus = LocalizationManager.Text("notifications.webhook_invalid");
                Settings.SlackStatusTone = NotificationTone.Warning;
                return false;
            }
            var payload = new JsonObject
            {
                ["text"] = $"*[{title}]*\n{message}"
            };
            var json = payload.ToJsonString();
            using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            
            using var response = await _httpClient.PostAsync(endpoint, content);
            if (response.IsSuccessStatusCode)
            {
                Settings.SlackStatus = LocalizationManager.Format("notifications.sent_at", DateTime.Now.ToString("HH:mm:ss"));
                Settings.SlackStatusTone = NotificationTone.Success;
                return true;
            }
            else
            {
                var errorBody = response.StatusCode.ToString();
                Settings.SlackStatus = LocalizationManager.Format("notifications.send_error", response.StatusCode, errorBody);
                Settings.SlackStatusTone = NotificationTone.Error;
                Log.Error($"Slack Notification Failed: {response.StatusCode} - {errorBody}");
            }
        }
        catch (Exception ex)
        {
            Settings.SlackStatus = LocalizationManager.Format("notifications.send_exception", ex.GetType().Name);
            Settings.SlackStatusTone = NotificationTone.Error;
            Log.Error($"Slack Error: {ex.GetType().Name}");
        }
        return false;
    }

    // ═══════════════════════════════════════════
    //  Scheduled Reset Alerts (Bot Token)
    // ═══════════════════════════════════════════

    private readonly HashSet<(string Provider, int Account, long ResetAt)> _scheduledResetKeys = new();

    /// <summary>
    /// Registers scheduled Slack reset alerts for accounts whose reset time is in the future.
    /// Skips if an alert has already been registered with the same signature key.
    /// </summary>
    public async Task ScheduleResetAlertsAsync(List<AccountDigestEntry> entries)
    {
        if (!Settings.EnableScheduledAlerts
            || string.IsNullOrWhiteSpace(Settings.SlackBotToken)
            || string.IsNullOrWhiteSpace(Settings.SlackChannelId))
            return;

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        lock (_scheduledResetKeys) _scheduledResetKeys.RemoveWhere(key => key.ResetAt <= now);
        int scheduled = 0;

        foreach (var entry in entries)
        {
            // Only target accounts where the reset time is in the future and currently unavailable
            if (entry.ResetAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() || entry.IsAvailable)
                continue;

            var message = $"🔄 *{entry.Provider}* `{entry.AccountName}`\n" +
                          LocalizationManager.Text("notifications.reset_reminder");
            var key = (entry.Provider, entry.AccountNumber, entry.ResetAt);
            lock (_scheduledResetKeys)
                if (!_scheduledResetKeys.Add(key)) continue;
            if (await ScheduleSlackMessageAsync(message, entry.ResetAt))
                scheduled++;
            else
                lock (_scheduledResetKeys) _scheduledResetKeys.Remove(key);
        }

        if (scheduled > 0)
        {
            Settings.ScheduledStatus = LocalizationManager.Format("notifications.scheduled_count", scheduled, DateTime.Now.ToString("HH:mm:ss"));
            Settings.ScheduledStatusTone = NotificationTone.Success;
        }
    }

    /// <summary>
    /// Schedules a test message to be sent 1 minute later via the Slack Bot API to verify scheduled alerts.
    /// </summary>
    public async Task SendScheduledTestAsync()
    {
        if (string.IsNullOrWhiteSpace(Settings.SlackBotToken))
        {
            Settings.ScheduledStatus = LocalizationManager.Text("notifications.bot_token_empty");
            Settings.ScheduledStatusTone = NotificationTone.Warning;
            return;
        }

        if (string.IsNullOrWhiteSpace(Settings.SlackChannelId))
        {
            Settings.ScheduledStatus = LocalizationManager.Text("notifications.channel_empty");
            Settings.ScheduledStatusTone = NotificationTone.Warning;
            return;
        }

        // Schedule test for 1 minute later
        long postAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60;
        Settings.ScheduledStatus = LocalizationManager.Text("notifications.scheduling_test");
        Settings.ScheduledStatusTone = NotificationTone.Info;

        bool success = await ScheduleSlackMessageAsync(
            $"✅ *{AppBrand.Name}* scheduled alert test!\nThis message was scheduled 1 minute ago.",
            postAt
        );

        if (!success)
        {
            // Status already updated by ScheduleSlackMessageAsync on failure
        }
        else
        {
            Settings.ScheduledStatus = LocalizationManager.Format("notifications.scheduled_test", DateTime.Now.ToString("HH:mm:ss"));
                Settings.ScheduledStatusTone = NotificationTone.Success;
        }
    }

    private async Task<bool> ScheduleSlackMessageAsync(string message, long postAt)
    {
        try
        {
            var payload = new JsonObject
            {
                ["channel"] = Settings.SlackChannelId,
                ["text"] = message,
                ["post_at"] = postAt
            };
            var json = payload.ToJsonString();
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://slack.com/api/chat.scheduleMessage")
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Settings.SlackBotToken);

            using var response = await _httpClient.SendAsync(request);
            var responseBody = await response.Content.ReadAsStringAsync();

            using var doc = JsonDocument.Parse(responseBody);
            bool ok = doc.RootElement.TryGetProperty("ok", out var okProp) && okProp.GetBoolean();

            if (ok)
            {
                Log.Info($"[SCHEDULED] Message scheduled for {DateTimeOffset.FromUnixTimeSeconds(postAt).ToLocalTime():MM/dd HH:mm}");
                return true;
            }
            else
            {
                string error = doc.RootElement.TryGetProperty("error", out var errProp) ? errProp.GetString() ?? "unknown" : "unknown";
                if (error.Length > 64 || error.Any(c => !char.IsAsciiLetterLower(c) && c != '_')) error = "unknown";
                Settings.ScheduledStatus = LocalizationManager.Format("notifications.schedule_error", error);
                Settings.ScheduledStatusTone = NotificationTone.Error;
                Log.Error($"Slack Schedule Failed: {error}");
                return false;
            }
        }
        catch (Exception ex)
        {
            Settings.ScheduledStatus = LocalizationManager.Format("notifications.schedule_exception", ex.GetType().Name);
            Settings.ScheduledStatusTone = NotificationTone.Error;
            Log.Error($"Slack Schedule Error: {ex.GetType().Name}");
            return false;
        }
    }
}
