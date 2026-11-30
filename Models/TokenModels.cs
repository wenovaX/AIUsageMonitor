using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using AIUsageMonitor.Localization;

namespace AIUsageMonitor.Models;

public class CloudAccount : INotifyPropertyChanged, IRefreshableAccount
{

    private ObservableCollection<ModelQuotaInfo> _quotas = new();
    private double _credits;
    private string _access_token = "";
    private ObservableCollection<string> _hiddenModels = new();
    private string _avatarUrl = "";
    private bool _isAnonymous;
    private bool _isRefreshing;
    private bool _isRefreshQueued;
    private bool _hasError;

    public string id { get; set; } = Guid.NewGuid().ToString();
    public string name { get; set; } = "";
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
    public string PlanDisplay
    {
        get
        {
            if (string.IsNullOrWhiteSpace(plan_type))
                return LocalizationManager.Text("workspace.plan_unknown");

            var value = plan_type.Trim();
            if (value.Contains("ultra", StringComparison.OrdinalIgnoreCase)) return "Google AI Ultra";
            if (value.Contains("pro", StringComparison.OrdinalIgnoreCase) ||
                value.Contains("premium", StringComparison.OrdinalIgnoreCase)) return "Google AI Pro";
            if (value.Contains("free", StringComparison.OrdinalIgnoreCase))
                return LocalizationManager.Text("workspace.plan_free");

            value = System.Text.RegularExpressions.Regex.Replace(value, "([a-z])([A-Z])", "$1 $2")
                .Replace('_', ' ').Replace('-', ' ').Trim();
            return System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(value.ToLowerInvariant());
        }
    }
    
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
    public string DisplayName => IsAnonymous ? $"Account {DisplayIndex + 1}" : name;
    
    [JsonIgnore]
    public string DisplayEmail => IsAnonymous ? provider : email;

    public ObservableCollection<string> HiddenModels
    {
        get => _hiddenModels;
        set { _hiddenModels = value; OnPropertyChanged(); }
    }

    public ObservableCollection<ModelQuotaInfo> quotas 
    { 
        get => _quotas; 
        set { 
            _quotas = value; 
            OnPropertyChanged(); 
        } 
    }

    public void UpdateQuotas(System.Collections.Generic.IEnumerable<ModelQuotaInfo> newQuotas)
    {
        bool structureChanged = false;
        var existingDict = System.Linq.Enumerable.ToDictionary(_quotas, q => q.display_name);
        var newDict = System.Linq.Enumerable.ToDictionary(newQuotas, q => q.display_name);

        foreach (var newQ in newQuotas)
        {
            if (existingDict.TryGetValue(newQ.display_name, out var oldQ))
            {
                // Equality check
                if (oldQ.percentage != newQ.percentage)
                    oldQ.percentage = newQ.percentage;
                
                if (!string.IsNullOrWhiteSpace(newQ.resetTime) && oldQ.resetTime != newQ.resetTime)
                    oldQ.resetTime = newQ.resetTime;
                    oldQ.ResetAt = newQ.ResetAt;
                    oldQ.ModelId = newQ.ModelId;
            }
            else
            {
                _quotas.Add(newQ);
                structureChanged = true;
            }
        }

        for (int i = _quotas.Count - 1; i >= 0; i--)
        {
            if (!newDict.ContainsKey(_quotas[i].display_name))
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
    private int _percentage;
    private string _resetTime = "";

    public string display_name { get; set; } = "";
    public string? ModelId { get; set; }
    public DateTimeOffset? ResetAt { get; set; }
    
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
