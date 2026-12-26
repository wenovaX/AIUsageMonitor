using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Models;

internal enum NotificationTone { Neutral, Warning, Info, Success, Error }

public class NotificationSettings : INotifyPropertyChanged
{
    private string _languageCode = "system";
    private string _themeCode = "dark";
    private bool _enableSlackNotifications = false;
    private string _slackWebhookUrl = string.Empty;
    private string _slackStatus = string.Empty;
    private NotificationTone _slackStatusTone;

    private bool _enableBackgroundRefresh = OperatingSystem.IsMacCatalyst();
    private int _refreshIntervalMinutes = 30;
    private int _maxConcurrentRefreshes = 2;

    private bool _hideDockOnClose = true;

#if !MACCATALYST
    [JsonIgnore]
#endif
    public bool HideDockOnClose
    {
        get => _hideDockOnClose;
        set
        {
            if (_hideDockOnClose == value) return;
            _hideDockOnClose = value;
            OnPropertyChanged();
        }
    }

    public bool EnableBackgroundRefresh
    {
        get => _enableBackgroundRefresh;
        set { _enableBackgroundRefresh = value; OnPropertyChanged(); }
    }

    public int RefreshIntervalMinutes
    {
        get => _refreshIntervalMinutes;
        set { _refreshIntervalMinutes = value; OnPropertyChanged(); OnPropertyChanged(nameof(RefreshIntervalDisplay)); }
    }

    public int MaxConcurrentRefreshes
    {
        get => _maxConcurrentRefreshes;
        set
        {
            var normalizedValue = Math.Clamp(value, 1, 5);
            if (_maxConcurrentRefreshes == normalizedValue)
                return;

            _maxConcurrentRefreshes = normalizedValue;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MaxConcurrentRefreshesDisplay));
            OnPropertyChanged(nameof(CanDecreaseMaxConcurrentRefreshes));
            OnPropertyChanged(nameof(CanIncreaseMaxConcurrentRefreshes));
        }
    }

    [JsonIgnore]
    public bool CanDecreaseMaxConcurrentRefreshes => MaxConcurrentRefreshes > 1;

    [JsonIgnore]
    public bool CanIncreaseMaxConcurrentRefreshes => MaxConcurrentRefreshes < 5;

    [JsonIgnore]
    public string RefreshIntervalDisplay => LocalizationManager.Format("app.refresh_interval_value", RefreshIntervalMinutes);

    [JsonIgnore]
    public string MaxConcurrentRefreshesDisplay => LocalizationManager.Format("settings.refresh_concurrency_value", MaxConcurrentRefreshes);

    public string LanguageCode
    {
        get => _languageCode;
        set { _languageCode = value; OnPropertyChanged(); }
    }

    public string ThemeCode
    {
        get => _themeCode;
        set
        {
            var theme = value == "light" ? "light" : "dark";
            if (_themeCode == theme)
                return;
            _themeCode = theme;
            OnPropertyChanged();
        }
    }

    public bool EnableSlackNotifications
    {
        get => _enableSlackNotifications;
        set { _enableSlackNotifications = value; OnPropertyChanged(); }
    }

    [JsonConverter(typeof(SlackSecretConverter))]
    public string SlackWebhookUrl
    {
        get => _slackWebhookUrl;
        set { _slackWebhookUrl = value; OnPropertyChanged(); }
    }

    [JsonIgnore]
    public string SlackStatus
    {
        get => string.IsNullOrEmpty(_slackStatus) ? LocalizationManager.Text("notifications.status_ready") : _slackStatus;
        set { _slackStatus = value; OnPropertyChanged(); }
    }

    [JsonIgnore]
    public Color SlackStatusColor => ToneColor(_slackStatusTone);

    internal NotificationTone SlackStatusTone
    {
        get => _slackStatusTone;
        set { _slackStatusTone = value; OnPropertyChanged(nameof(SlackStatusColor)); }
    }

    // ── Scheduled Reset Alerts (Bot Token) ──
    private bool _enableScheduledAlerts = false;
    private string _slackBotToken = string.Empty;
    private string _slackChannelId = string.Empty;
    private string _scheduledStatus = string.Empty;
    private NotificationTone _scheduledStatusTone;

    public bool EnableScheduledAlerts
    {
        get => _enableScheduledAlerts;
        set { _enableScheduledAlerts = value; OnPropertyChanged(); }
    }

    [JsonConverter(typeof(SlackSecretConverter))]
    public string SlackBotToken
    {
        get => _slackBotToken;
        set { _slackBotToken = value; OnPropertyChanged(); }
    }

    public string SlackChannelId
    {
        get => _slackChannelId;
        set { _slackChannelId = value; OnPropertyChanged(); }
    }

    [JsonIgnore]
    public string ScheduledStatus
    {
        get => string.IsNullOrEmpty(_scheduledStatus) ? LocalizationManager.Text("notifications.status_ready") : _scheduledStatus;
        set { _scheduledStatus = value; OnPropertyChanged(); }
    }

    [JsonIgnore]
    public Color ScheduledStatusColor => ToneColor(_scheduledStatusTone);

    internal NotificationTone ScheduledStatusTone
    {
        get => _scheduledStatusTone;
        set { _scheduledStatusTone = value; OnPropertyChanged(nameof(ScheduledStatusColor)); }
    }

    internal void RefreshStatusColors()
    {
        OnPropertyChanged(nameof(SlackStatusColor));
        OnPropertyChanged(nameof(ScheduledStatusColor));
    }

    private static Color ToneColor(NotificationTone tone) => AppPalette.Get(tone switch
    {
        NotificationTone.Warning => "Warning",
        NotificationTone.Info => "Info",
        NotificationTone.Success => "Success",
        NotificationTone.Error => "Danger",
        _ => "TextMuted"
    });

    // Persisted fields are values or immutable strings. Never retain UI subscribers.
    internal NotificationSettings Snapshot()
    {
        var copy = (NotificationSettings)MemberwiseClone();
        copy.PropertyChanged = null;
        return copy;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Slack 다이제스트에 전달할 계정 상태 요약 항목
/// </summary>
public record AccountDigestEntry(
    string Provider,        // "Codex", "Google"
    string AccountName,     // 이메일 또는 계정 식별자
    int UsagePercent,       // 현재 사용량 (%)
    bool IsAvailable,       // 사용 가능 여부
    long ResetAt            // 리셋 시각 (Unix timestamp)
)
{
    public string ResetTimeFormatted =>
        ResetAt > 0
            ? DateTimeOffset.FromUnixTimeSeconds(ResetAt).ToLocalTime().ToString("MM/dd HH:mm")
            : "N/A";
}
