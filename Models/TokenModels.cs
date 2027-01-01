using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Models;

public class CloudAccount : INotifyPropertyChanged, IRefreshableAccount
{
    [JsonIgnore] public bool HasCredentialConflict { get; internal set; }

    private ObservableCollection<ModelQuotaInfo> _quotas = new();
    private double _credits;
    public bool? CreditsReported { get; set; }
    public DateTimeOffset? CreditsCheckedAt { get; set; }
    public bool CreditsStale { get; set; }
    internal bool GoogleSessionOnly { get; set; }
    // Only a confirmed private CLI login failure can request repair. This is
    // independent of the Google connection and is rechecked on each app run.
    // Display state belongs to this in-memory row only. Authentication and
    // terminal launch must still resolve and verify the actual private home.
    [JsonIgnore] internal bool AgyLinked { get; set; }
    [JsonIgnore] internal bool AgyNeedsRelink { get; set; }
    internal bool HasGoogleLogin => !string.IsNullOrWhiteSpace(refresh_token) || !string.IsNullOrWhiteSpace(access_token);
    internal bool HasCreditBalance => CreditsReported ?? (credits != 0);
    private string _access_token = "";
    private ObservableCollection<string> _hiddenModels = new();
    private string _avatarUrl = "";
    private bool _isAnonymous;
    private bool _isRefreshing;
    private bool _isRefreshQueued;
    private bool _hasError;

    public string id { get; set; } = Guid.NewGuid().ToString();
    public string name { get; set => field = value ?? ""; } = "";
    public string email { get; set; } = "";
    public string avatar_url
    {
        get => _avatarUrl;
        set
        {
            if (_avatarUrl == value)
                return;

            _avatarUrl = value;
            OnPropertyChanged();
        }
    }
    public string provider { get; set; } = "Google";
    private string _planType = "";
    public string plan_type
    {
        get => _planType;
        set
        {
            if (_planType == value)
                return;
            _planType = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(PlanDisplay));
        }
    }

    [JsonIgnore]
    public string PlanDisplay => ProviderPlans.Resolve(AiProvider.Antigravity, plan_type).Display;

    [JsonIgnore]
    public string access_token 
    { 
        get => _access_token; 
        set { _access_token = value; OnPropertyChanged(); } 
    }
    
    [JsonIgnore]
    public string? refresh_token { get; set; }
    public DateTime? last_updated { get; set; }

    public double credits 
    { 
        get => _credits; 
        set { _credits = value; OnPropertyChanged(); } 
    }

    [JsonIgnore]
    public bool IsRefreshing
    {
        get => _isRefreshing;
        set { _isRefreshing = value; OnPropertyChanged(); }
    }

    [JsonIgnore]
    public bool IsRefreshQueued
    {
        get => _isRefreshQueued;
        set { _isRefreshQueued = value; OnPropertyChanged(); }
    }

    [JsonIgnore]
    public bool HasError
    {
        get => _hasError;
        set { _hasError = value; OnPropertyChanged(); }
    }

    private string _lastErrorMessage = "";
    [JsonIgnore]
    public string LastErrorMessage
    {
        get => _lastErrorMessage;
        set { _lastErrorMessage = value; OnPropertyChanged(); }
    }

    // For Simple Binding to avoid MultiBinding errors
    public bool IsAnonymous
    {
        get => _isAnonymous;
        set 
        { 
            _isAnonymous = value; 
            OnPropertyChanged(); 
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(DisplayEmail));
        }
    }

    [JsonIgnore]
    public string DisplayName => GetDisplayName(IsAnonymous, DisplayIndex);
    internal string GetDisplayName(bool anonymous, int index) =>
        anonymous || string.IsNullOrWhiteSpace(name) ? $"Account {index + 1}" : name;
    
    [JsonIgnore]
    public string DisplayEmail => IsAnonymous ? provider : email;

    public ObservableCollection<string> HiddenModels
    {
        get => _hiddenModels;
        set { _hiddenModels = value ?? []; OnPropertyChanged(); }
    }

    public ObservableCollection<ModelQuotaInfo> quotas 
    { 
        get => _quotas; 
        set { 
            _quotas = value ?? [];
            OnPropertyChanged(); 
        } 
    }

    public void UpdateQuotas(IEnumerable<ModelQuotaInfo> newQuotas)
    {
        static (string Model, int? Window) Key(ModelQuotaInfo q) => (q.ModelId ?? q.display_name, q.WindowDurationSeconds);

        // Materialize before modifying bound rows. Multiple CLI groups can map to one window.
        var incoming = new Dictionary<(string, int?), ModelQuotaInfo>(_quotas.Count);
        foreach (var quota in newQuotas)
        {
            var key = Key(quota);
            if (!incoming.TryGetValue(key, out var current) || quota.IsPreferredTo(current))
                incoming[key] = quota;
        }

        var existing = new Dictionary<(string, int?), ModelQuotaInfo>(_quotas.Count);
        foreach (var quota in _quotas)
            existing.TryAdd(Key(quota), quota);
        if (existing.Count != _quotas.Count)
            quotas = new(existing.Values);

        bool structureChanged = false;
        foreach (var (key, newQ) in incoming)
        {
            if (existing.TryGetValue(key, out var oldQ))
            {
                if (oldQ.percentage != newQ.percentage)
                    oldQ.percentage = newQ.percentage;

                if (oldQ.resetTime != newQ.resetTime)
                    oldQ.resetTime = newQ.resetTime;
                oldQ.ResetAt = newQ.ResetAt;
                oldQ.RemainingFraction = newQ.RemainingFraction;
                oldQ.Disabled = newQ.Disabled;
                oldQ.CachedUntil = newQ.CachedUntil;
                oldQ.ModelId = newQ.ModelId;
                oldQ.RequiresCredits = newQ.RequiresCredits;
            }
            else
            {
                _quotas.Add(newQ);
                structureChanged = true;
            }
        }

        for (int i = _quotas.Count - 1; i >= 0; i--)
        {
            if (!incoming.ContainsKey(Key(_quotas[i])))
            {
                _quotas.RemoveAt(i);
                structureChanged = true;
            }
        }

        if (structureChanged)
            OnPropertyChanged(nameof(quotas));
    }

    [JsonIgnore]
    public int DisplayIndex 
    { 
        get => _displayIndex; 
        set { _displayIndex = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayName)); } 
    }
    private int _displayIndex;

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class ModelQuotaInfo : INotifyPropertyChanged
{
    // Only set on a previously verified CLI window carried through a failed probe.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? CachedUntil { get; set; }
    public double? RemainingFraction { get; set; }
    [JsonIgnore]
    public double RemainingPercent => RemainingFraction is double fraction && double.IsFinite(fraction) && fraction is >= 0 and <= 1
        ? fraction * 100 : Math.Clamp(percentage, 0, 100);
    public bool Disabled { get; set; }

    // A disabled row has no balance. Prefer a reported value (including zero),
    // then the more restrictive reading for the same window.
    internal bool IsPreferredTo(ModelQuotaInfo other) =>
        Disabled != other.Disabled ? !Disabled : RemainingPercent < other.RemainingPercent;

    private int _percentage;
    private string _resetTime = "";

    public string display_name { get; set => field = value ?? ""; } = "";
    public string? ModelId { get; set; }
    public DateTimeOffset? ResetAt { get; set; }
    public int? WindowDurationSeconds { get; set; }
    public bool? RequiresCredits { get; set; }
    
    public int percentage 
    { 
        get => _percentage; 
        set { if (_percentage == value) return; _percentage = value; OnPropertyChanged(); } 
    }
    
    public string resetTime 
    { 
        get => _resetTime; 
        set { if (_resetTime == value) return; _resetTime = value; OnPropertyChanged(); } 
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class QuotaData
{
    public Dictionary<string, ModelQuotaInfo> models { get; set; } = new();
    public string PlanType { get; set; } = "";
    internal double? Credits { get; init; }
}

public class TokenResponse
{
    public string access_token { get; set; } = "";
    public string refresh_token { get; set; } = "";
    public int expires_in { get; set; }
}

public class UserInfo
{
    public string name { get; set; } = "";
    public string email { get; set; } = "";
    public string picture { get; set; } = "";
}
