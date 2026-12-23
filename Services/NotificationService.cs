using AIUsageMonitor.Models;
using AIUsageMonitor.Localization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIUsageMonitor.Services;

public class NotificationService
{
    private const string FileName = "notification_settings.json";
    private readonly string _filePath;
    private readonly HttpClient _httpClient = new();
    private string _lastDigestHash = string.Empty;
    public NotificationSettings Settings { get; private set; } = new();

    public NotificationService()
    {
        _filePath = AppDataPaths.GetDataFilePath(FileName, FileSystem.AppDataDirectory);
        LoadSettings();
        
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(NotificationSettings.SlackStatus) or nameof(NotificationSettings.SlackStatusColor) or
                nameof(NotificationSettings.ScheduledStatus) or nameof(NotificationSettings.ScheduledStatusColor)))
                SaveSettings();
        };
    }

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var settings = JsonFileUtility.Read<NotificationSettings>(_filePath);
                if (settings != null) Settings = settings;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to load notification settings: {ex.Message}");
        }
    }

    private void SaveSettings()
    {
        try
        {
            JsonFileUtility.Write(_filePath, Settings);
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to save notification settings: {ex.Message}");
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

        var available = entries.Where(e => e.IsAvailable).ToList();
        if (available.Count == 0)
            return;

        // Hash-based duplicate prevention: skip if resetAt combination is identical
        var digestKey = string.Join("|", available.Select(e => $"{e.Provider}_{e.AccountName}_{e.ResetAt}"));
        var digestHash = digestKey.GetHashCode().ToString();
        if (digestHash == _lastDigestHash)
            return;

        _lastDigestHash = digestHash;

        // 메시지 구성
        var lines = new List<string> { "*[AIUsageMonitor] Available Accounts*" };
        foreach (var group in available.GroupBy(e => e.Provider))
        {
            lines.Add($"\n📌 *{group.Key}*");
            foreach (var entry in group)
            {
                lines.Add($"  • {entry.AccountName} — {entry.UsagePercent}% used (resets {entry.ResetTimeFormatted})");
            }
        }

        await SendSlackMessageAsync("Available Accounts Digest", string.Join("\n", lines));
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

        if (!Settings.SlackWebhookUrl.StartsWith("https://hooks.slack.com/"))
        {
            Settings.SlackStatus = LocalizationManager.Text("notifications.webhook_invalid");
            Settings.SlackStatusTone = NotificationTone.Warning;
            return;
        }

        Settings.SlackStatus = LocalizationManager.Text("notifications.sending");
        Settings.SlackStatusTone = NotificationTone.Info;
        await SendSlackMessageAsync("AIUsageMonitor Test", "✅ Slack integration is working! You will receive alerts here.");
    }

    private async Task SendSlackMessageAsync(string title, string message)
    {
        try
        {
            var payload = new JsonObject
            {
                ["text"] = $"*[{title}]*\n{message}"
            };
            var json = payload.ToJsonString();
            var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            
            var response = await _httpClient.PostAsync(Settings.SlackWebhookUrl, content);
            if (response.IsSuccessStatusCode)
            {
                Settings.SlackStatus = LocalizationManager.Format("notifications.sent_at", DateTime.Now.ToString("HH:mm:ss"));
                Settings.SlackStatusTone = NotificationTone.Success;
            }
            else
            {
                var errorBody = await response.Content.ReadAsStringAsync();
                Settings.SlackStatus = LocalizationManager.Format("notifications.send_error", response.StatusCode, errorBody);
                Settings.SlackStatusTone = NotificationTone.Error;
                Log.Error($"Slack Notification Failed: {response.StatusCode} - {errorBody}");
            }
        }
        catch (Exception ex)
        {
            Settings.SlackStatus = LocalizationManager.Format("notifications.send_exception", ex.Message);
            Settings.SlackStatusTone = NotificationTone.Error;
            Log.Error($"Slack Error: {ex.Message}");
        }
    }

    // ═══════════════════════════════════════════
    //  Scheduled Reset Alerts (Bot Token)
    // ═══════════════════════════════════════════

    private readonly HashSet<string> _scheduledResetKeys = new();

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
        int scheduled = 0;

        foreach (var entry in entries)
        {
            // Only target accounts where the reset time is in the future and currently unavailable
            if (entry.ResetAt <= now || entry.IsAvailable)
                continue;

            string key = $"{entry.Provider}_{entry.AccountName}_{entry.ResetAt}";
            if (_scheduledResetKeys.Contains(key))
                continue;

            var message = $"🔄 *{entry.Provider}* account `{entry.AccountName}` is now reset and available!\n" +
                          $"Previous usage: {entry.UsagePercent}%";

            bool success = await ScheduleSlackMessageAsync(message, entry.ResetAt);
            if (success)
            {
                _scheduledResetKeys.Add(key);
                scheduled++;
            }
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
            "✅ *AIUsageMonitor* scheduled alert test!\nThis message was scheduled 1 minute ago.",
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
            var request = new HttpRequestMessage(HttpMethod.Post, "https://slack.com/api/chat.scheduleMessage")
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Settings.SlackBotToken);

            var response = await _httpClient.SendAsync(request);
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
                Settings.ScheduledStatus = LocalizationManager.Format("notifications.schedule_error", error);
                Settings.ScheduledStatusTone = NotificationTone.Error;
                Log.Error($"Slack Schedule Failed: {error}");
                return false;
            }
        }
        catch (Exception ex)
        {
            Settings.ScheduledStatus = LocalizationManager.Format("notifications.schedule_exception", ex.Message);
            Settings.ScheduledStatusTone = NotificationTone.Error;
            Log.Error($"Slack Schedule Error: {ex.Message}");
            return false;
        }
    }
}
