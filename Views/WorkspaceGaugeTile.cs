using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal sealed class WorkspaceGaugeTile : Grid
{
    private static readonly Style PlainButtonStyle = new(typeof(Button));
    private readonly WorkspaceGaugeDrawable _drawable = new();
    private readonly GraphicsView _gauge = new() { Margin = new Thickness(2, 5, 2, 4), InputTransparent = true };
    private readonly Border _apiSurface = new()
    {
        Margin = new Thickness(2, 5, 2, 4), InputTransparent = true, IsVisible = false,
        StrokeThickness = 1, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 }
    };
    private readonly Label _name = CreateLabel(12);
    private readonly Label _apiValue = CreateLabel(16, bold: true);
    private readonly Label _apiCaption = CreateLabel(9);
    private readonly WorkspaceArcLabel _upperCaption = new(237, true, false);
    private readonly WorkspaceArcLabel _upperValue = new(303, true, true);
    private readonly WorkspaceArcLabel _lowerValue = new(57, false, true);
    private readonly WorkspaceArcLabel _lowerCaption = new(123, false, false);
    private readonly BoxView _upperDivider = CreateDivider(-39);
    private readonly BoxView _lowerDivider = CreateDivider(39);
    private readonly Border _refreshFeedback = new()
    {
        IsVisible = false, InputTransparent = true, StrokeThickness = 0,
        HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
        WidthRequest = 40, HeightRequest = 40,
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(20) }
    };
    private readonly ActivityIndicator _refreshSpinner = new()
    {
        WidthRequest = 20, HeightRequest = 20,
        IsVisible = false, IsRunning = false, VerticalOptions = LayoutOptions.Center,
        HorizontalOptions = LayoutOptions.Center
    };
    private readonly Label _refreshIcon = new()
    {
        FontSize = 21, FontAttributes = FontAttributes.Bold,
        VerticalOptions = LayoutOptions.Center, HorizontalOptions = LayoutOptions.Center,
        HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center
    };
    private readonly Label _tagText = new()
    {
        FontSize = 9,
        LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1, WidthRequest = 64
    };
    private readonly Label _planText = new()
    {
        FontSize = 8, FontAttributes = FontAttributes.Bold,
        LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1, WidthRequest = 38
    };
    private readonly Label _statusText = new()
    {
        FontSize = 10,
        MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation
    };
    private readonly Border _tag;
    private readonly Border _planTag;
    private readonly HorizontalStackLayout _identityTags = new()
    {
        Spacing = 3,
        HorizontalOptions = LayoutOptions.Center,
        VerticalOptions = LayoutOptions.Start,
        Margin = new Thickness(0, 1, 0, 0),
        InputTransparent = true
    };
    private readonly Border _status;
    private ProviderAccount? _account;
    private Label? _resetCueText;
    private Border? _resetCue;
    private int? _resetCueMinutes;
    private string _description = "";
    private readonly BoxView _feedback = new()
    {
        WidthRequest = 108, HeightRequest = 108, CornerRadius = 54, Opacity = 0, InputTransparent = true,
        HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center
    };
    private readonly Button _hitArea = new() { BackgroundColor = Colors.Transparent, BorderWidth = 0, Style = PlainButtonStyle };
    private AiProvider? _provider;
    private IReadOnlyList<ProviderQuota> _quotas = [];
    private bool _error;
    private bool _hover;
    private bool _pressed;
    private bool _selected;
    private enum RefreshPhase { Idle, Queued, Running }
    private RefreshPhase _refreshPhase;
    private int _refreshFeedbackVersion;

    public WorkspaceGaugeTile(Action selected, Action<TappedEventArgs> openMenu)
    {
        WidthRequest = 130;
        HeightRequest = 126;
        Margin = new Thickness(3, 3);
        _gauge.Drawable = _drawable;
        _name.Margin = new Thickness(20, 0);
        _apiValue.Margin = new Thickness(14, 0);
        _apiValue.TranslationY = 18;
        _apiValue.IsVisible = false;
        _apiCaption.Margin = new Thickness(10, 0);
        _apiCaption.TranslationY = 36;
        _apiCaption.IsVisible = false;
        _refreshFeedback.Content = new Grid { Children = { _refreshSpinner, _refreshIcon } };

        var labels = new Grid
        {
            InputTransparent = true,
            Children =
            {
                _upperCaption, _upperDivider, _upperValue, _name, _apiValue, _apiCaption, _lowerCaption, _lowerDivider, _lowerValue
            }
        };
        _tag = CreateTag(_tagText, AppPalette.Get("WorkspaceSelection"), LayoutOptions.Center, LayoutOptions.Center, Thickness.Zero);
        _planTag = CreateTag(_planText, AppPalette.Get("PlanUnknownSurface"), LayoutOptions.Center, LayoutOptions.Center, Thickness.Zero);
        _identityTags.Children.Add(_tag);
        _identityTags.Children.Add(_planTag);
        _status = CreateTag(_statusText, AppPalette.Get("BadgeWarningSurface"), LayoutOptions.End, LayoutOptions.End, new(0, 0, 7, 0));
        _hitArea.Clicked += (_, _) => selected();
        _hitArea.Pressed += (_, _) => { _pressed = true; UpdateFeedback(); };
        _hitArea.Released += (_, _) => { _pressed = false; UpdateFeedback(); };
        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += (_, _) => { _hover = true; UpdateFeedback(); };
        pointer.PointerExited += (_, _) => { _hover = false; _pressed = false; UpdateFeedback(); };
        _hitArea.GestureRecognizers.Add(pointer);
        var contextTap = new TapGestureRecognizer { Buttons = ButtonsMask.Secondary };
        contextTap.Tapped += (_, e) => openMenu(e);
        _hitArea.GestureRecognizers.Add(contextTap);
        Children.Add(_apiSurface);
        Children.Add(_feedback);
        Children.Add(_gauge);
        Children.Add(labels);
        Children.Add(_identityTags);
        Children.Add(_status);
        Children.Add(_hitArea);
        Children.Add(_refreshFeedback);
        ApplyTheme();
    }

    internal void ApplyTheme()
    {
        _name.TextColor = AppPalette.Get("TextPrimary");
        _apiCaption.TextColor = AppPalette.Get("TextMuted");
        _apiSurface.BackgroundColor = AppPalette.Get("Surface");
        _apiSurface.Stroke = new SolidColorBrush(AppPalette.Get("Outline"));
        _feedback.Color = AppPalette.Get("GaugeFeedback");
        _upperDivider.Color = _lowerDivider.Color = AppPalette.Get("TextMuted");
        _refreshFeedback.BackgroundColor = AppPalette.Get("RefreshOverlay");
        _refreshSpinner.Color = AppPalette.Get("Success");
        _refreshIcon.TextColor = AppPalette.Get(_refreshIcon.Text switch
        {
            "!" => "Danger",
            "✓" => "Success",
            _ => "WorkspaceResetSoon"
        });
        _statusText.TextColor = AppPalette.Get("BadgeStatusText");
        if (_resetCue is not null && _resetCueText is not null)
        {
            _resetCue.BackgroundColor = AppPalette.Get("RefillSurface");
            _resetCueText.TextColor = AppPalette.Get("WorkspaceResetSoon");
        }
        if (_account is { } account)
        {
            ApplyPlanColors(account.Tier);
            ApplyGaugeColors(account.Provider);
            ApplyStatusColor(account);
        }
    }

    private void ApplyPlanColors(ProviderPlanTier tier)
    {
        string prefix = $"Plan{tier}";
        _planTag.BackgroundColor = AppPalette.Get($"{prefix}Surface");
        _planText.TextColor = AppPalette.Get($"{prefix}Text");
    }

    private void ApplyGaugeColors(AiProvider provider)
    {
        var identity = WorkspaceProviderIdentity.For(provider);
        _tagText.Text = $"{identity.Mark}  {provider.Label()}";
        _tagText.TextColor = identity.ShortArc;
        _apiValue.TextColor = identity.ShortArc;
        _tag.BackgroundColor = identity.Tag;
        if (_account?.ApiMetrics is not null)
        {
            _apiSurface.BackgroundColor = identity.DrawerTint;
            _apiSurface.Stroke = new SolidColorBrush(identity.ShortArc.WithAlpha(0.45f));
        }
        bool antigravity = provider == AiProvider.Antigravity;
        var first = _quotas.Count > 0 ? _quotas[0] : null;
        bool hasUpper = antigravity
            ? first?.WindowDurationSeconds == ProviderQuotaSummary.FiveHourWindow
            : _quotas.Count > 1;
        var upper = hasUpper ? first : null;
        var lower = hasUpper && _quotas.Count == 1 ? null : _quotas.LastOrDefault();
        SetQuota(_upperCaption, _upperValue, _upperDivider, upper, identity.ShortArc, _error, showWindow: antigravity);
        SetQuota(_lowerCaption, _lowerValue, _lowerDivider, lower, identity.LongArc, _error, showWindow: antigravity);
        _drawable.Update(upper, lower, identity, _error);
        _gauge.Invalidate();
    }

    internal static string WindowLabel(ProviderQuota quota) => quota.WindowDurationSeconds switch
    {
        ProviderQuotaSummary.FiveHourWindow => "5h",
        ProviderQuotaSummary.WeeklyWindow => LocalizationManager.Text("codex.weekly"),
        int seconds => CodexApiService.FormatWindowName(seconds),
        _ => ""
    };

    private void ApplyStatusColor(ProviderAccount account)
    {
        bool exhausted = !account.HasError && (account.RequiresSubscription || IsAccountExhausted(account, _quotas));
        _status.BackgroundColor = AppPalette.Get(exhausted ? "BadgeDangerSurface" : "BadgeWarningSurface");
    }

    public void Update(ProviderAccount account, string name, IReadOnlyList<ProviderQuota> quotas, bool isSelected, DateTimeOffset now)
    {
        bool quotaChanged = _provider != account.Provider || _error != account.HasError || !_quotas.SequenceEqual(quotas);
        string planDisplay = ShortPlanLabel(account.PlanDisplay, account.Provider);
        bool planChanged = _planText.Text != planDisplay || _account?.Tier != account.Tier;
        bool apiChanged = _account?.ApiMetrics != account.ApiMetrics;
        _account = account;
        if (!quotaChanged && !planChanged && !apiChanged && _name.Text == name)
        {
            SetSelected(isSelected);
            UpdateRefreshState(account.IsRefreshing, account.IsRefreshQueued, account.HasError);
            UpdateResetCue(now);
            return;
        }

        _name.Text = name;
        bool api = account.ApiMetrics is not null;
        _gauge.IsVisible = !api;
        _apiSurface.IsVisible = api;
        _apiCaption.IsVisible = _apiValue.IsVisible = api;
        _feedback.CornerRadius = api ? 12 : 54;
        _name.TranslationY = api ? -9 : 0;
        _apiValue.Text = account.ApiMetrics?.Value;
        _apiCaption.Text = account.ApiMetrics?.Label;
        _planText.Text = planDisplay;
        _planTag.IsVisible = !string.IsNullOrWhiteSpace(_planText.Text) && _planText.Text != "—";
        if (planChanged)
            ApplyPlanColors(account.Tier);
        if (quotaChanged)
        {
            _provider = account.Provider;
            _quotas = quotas;
            _error = account.HasError;
            ApplyGaugeColors(account.Provider);
        }
        SetSelected(isSelected);
        UpdateRefreshState(account.IsRefreshing, account.IsRefreshQueued, account.HasError);
        var descriptions = quotas.Select(quota => $"{ScopeLabel(quota)} {WindowLabel(quota)} {RemainingLabel(quota, account.HasError)}");
        _description = string.Join(", ", new[] { account.Provider.Label(), name }
            .Concat(descriptions).Append(account.PlanDisplay ?? "")
            .Append(account.ApiMetrics is { } metrics ? $"{metrics.Label} {metrics.Value}" : "")
            .Where(part => part.Length > 0));
        if (!UpdateResetCue(now))
            UpdateDescription();
    }

    public bool UpdateResetCue(DateTimeOffset now)
    {
        bool statusChanged = UpdateStatus(now);
        TimeSpan? earliestReset = null;
        ProviderQuota? refillQuota = null;
        TimeSpan? earliestRefill = null;
        if (!_error)
        {
            foreach (var quota in _quotas)
            {
                if (ProviderQuotaSummary.TimeUntilUsableReset(quota, now) is { } remaining &&
                    (earliestReset is null || remaining < earliestReset.Value))
                    earliestReset = remaining;

                if (ProviderQuotaSummary.TimeUntilRefillReset(quota, now) is { } refill &&
                    (earliestRefill is null || refill < earliestRefill.Value))
                {
                    earliestRefill = refill;
                    refillQuota = quota;
                }
            }
        }
        int? minutes = earliestReset is { } soon ? (int)Math.Ceiling(soon.TotalMinutes) : null;
        int? refillMinutes = earliestRefill is { } refillSoon ? (int)Math.Ceiling(refillSoon.TotalMinutes) : null;
        string? refillScope = refillQuota is null ? null : StatusScopeLabel(refillQuota);
        if (_resetCueMinutes == minutes && _refillCueMinutes == refillMinutes &&
            _refillCueScope == refillScope && !statusChanged)
            return false;

        _resetCueMinutes = minutes;
        _refillCueMinutes = refillMinutes;
        _refillCueScope = refillScope;
        int? displayedMinutes = minutes ?? refillMinutes;
        // A tile has room for one footer badge. Keep the other cue in the tooltip.
        if (!_status.IsVisible && displayedMinutes is { } count)
        {
            if (_resetCue is null)
            {
                _resetCueText = new Label { FontSize = 10, TextColor = AppPalette.Get("WorkspaceResetSoon") };
                _resetCue = CreateTag(_resetCueText, AppPalette.Get("RefillSurface"), LayoutOptions.Start,
                    LayoutOptions.End, new(2, 0, 0, 0));
                Children.Insert(Children.IndexOf(_hitArea), _resetCue);
            }
            _resetCueText!.Text = minutes is not null
                ? LocalizationManager.Format("workspace.reset_countdown_short", count)
                : LocalizationManager.Format("workspace.refill_countdown_short", refillScope, count);
            _resetCue.IsVisible = true;
        }
        else if (_resetCue is not null)
        {
            _resetCue.IsVisible = false;
        }

        UpdateDescription();
        return true;
    }

    private int? _refillCueMinutes;
    private string? _refillCueScope;

    private bool UpdateStatus(DateTimeOffset now)
    {
        if (_account is null)
            return false;

        string status = GetStatus(_account, _quotas, now, compact: true);
        if (_statusText.Text == status)
            return false;

        _statusText.Text = status;
        ApplyStatusColor(_account);
        _status.IsVisible = status.Length != 0;
        return true;
    }

    private void UpdateDescription()
    {
        var status = _account is null ? "" : GetStatus(_account, _quotas);
        string description = status.Length > 0 ? $"{_description}, {status}" : _description;
        description = _resetCueMinutes is { } minutes
            ? $"{description}, {LocalizationManager.Format("workspace.usable_quota_reset_countdown", minutes)}"
            : _refillCueMinutes is { } refillMinutes
                ? $"{description}, {LocalizationManager.Format("workspace.quota_refill_countdown", _refillCueScope, refillMinutes)}"
                : description;
        SemanticProperties.SetDescription(_hitArea, description);
        ToolTipProperties.SetText(_hitArea, description);
    }

    public void FocusTile() => _hitArea.Focus();

    public void SetSelected(bool selected)
    {
        if (_selected == selected)
            return;

        _selected = selected;
        UpdateFeedback();
    }

    private void UpdateFeedback()
    {
        _feedback.Opacity = _pressed ? 1 : _selected ? (_hover ? 0.91 : 0.62) : _hover ? 0.75 : 0;
    }

    internal void UpdateRefreshState(bool refreshing, bool queued, bool failed, bool canceled = false)
    {
        var phase = refreshing ? RefreshPhase.Running : queued ? RefreshPhase.Queued : RefreshPhase.Idle;
        if (phase == _refreshPhase)
            return;

        bool wasRunning = _refreshPhase == RefreshPhase.Running;
        _refreshPhase = phase;
        int version = ++_refreshFeedbackVersion;
        _refreshFeedback.CancelAnimations();
        _refreshFeedback.Scale = 1;
        _refreshFeedback.Opacity = 1;
        bool running = phase == RefreshPhase.Running;
        _refreshSpinner.IsVisible = running;
        _refreshSpinner.IsRunning = running;
        _refreshIcon.IsVisible = !running;
        if (phase != RefreshPhase.Idle)
        {
            _refreshIcon.Text = "◷";
            _refreshIcon.TextColor = AppPalette.Get("WorkspaceResetSoon");
            _refreshFeedback.IsVisible = true;
            SemanticProperties.SetDescription(_refreshFeedback, LocalizationManager.Text(
                running ? "workspace.refreshing" : "workspace.refresh_waiting"));
        }
        else if (wasRunning && !canceled)
            _ = ShowRefreshResultAsync(version, failed);
        else
            _refreshFeedback.IsVisible = false;
    }

    private async Task ShowRefreshResultAsync(int version, bool failed)
    {
        _refreshIcon.Text = failed ? "!" : "✓";
        _refreshIcon.TextColor = AppPalette.Get(failed ? "Danger" : "Success");
        SemanticProperties.SetDescription(_refreshFeedback, LocalizationManager.Text(
            failed ? "workspace.refresh_failed" : "workspace.refresh_complete"));
        _refreshFeedback.Scale = 0.82;
        await _refreshFeedback.ScaleToAsync(1, 230, Easing.SpringOut);
        if (_refreshFeedbackVersion != version)
            return;
        await Task.Delay(420);
        if (_refreshFeedbackVersion != version)
            return;

        await _refreshFeedback.FadeToAsync(0, 140);
        if (_refreshFeedbackVersion != version)
            return;
        _refreshFeedback.IsVisible = false;
    }

    public static string GetStatus(ProviderAccount account, IReadOnlyList<ProviderQuota> quotas, DateTimeOffset? now = null, bool compact = false)
    {
        if (account.ApiMetrics is not null)
            return account.HasError ? LocalizationManager.Text("api_projects.unavailable") : "";

        if (account.HasError)
            return LocalizationManager.Text("workspace.account_issue");
        if (account.RequiresSubscription)
            return LocalizationManager.Text("codex.subscription_required");
        if (quotas.Count == 0)
            return LocalizationManager.Text("workspace.quota_pending");

        var usable = quotas.Where(quota => quota.Limit > 0).ToArray();
        var exhausted = usable.Where(IsQuotaExhausted).ToArray();
        if (account.Provider == AiProvider.Antigravity && usable.Any(q => q.WindowDurationSeconds == ProviderQuotaSummary.WeeklyWindow && IsQuotaExhausted(q)))
            return LocalizationManager.Format("workspace.quota_windows_exhausted", string.Join(" · ", exhausted.Select(StatusScopeLabel)));
        if (account.Provider == AiProvider.Codex && usable.Any(quota => IsWeeklyQuota(quota) && IsQuotaExhausted(quota)))
            return LocalizationManager.Text("workspace.quota_exhausted");
        if (usable.Length > 0 && exhausted.Length == usable.Length)
        {
            var soonRefill = exhausted
                .Select(quota => (Quota: quota, Remaining: ProviderQuotaSummary.TimeUntilRefillReset(quota, now ?? DateTimeOffset.Now)))
                .Where(item => item.Remaining.HasValue)
                .OrderBy(item => item.Remaining)
                .FirstOrDefault();
            if (soonRefill.Remaining is { } refillIn)
                return LocalizationManager.Format("workspace.quota_refill_soon", StatusScopeLabel(soonRefill.Quota), (int)Math.Ceiling(refillIn.TotalMinutes));
            if (account.Provider == AiProvider.Antigravity)
                return LocalizationManager.Format("workspace.quota_windows_exhausted",
                    string.Join(" · ", exhausted.Select(StatusScopeLabel)));
            return LocalizationManager.Text("workspace.quota_exhausted");
        }
        if (exhausted.Length > 0)
        {
            var remaining = usable.First(quota => !IsQuotaExhausted(quota));
            var time = now ?? DateTimeOffset.Now;
            var soonRefill = exhausted
                .Select(quota => (Quota: quota, Remaining: ProviderQuotaSummary.TimeUntilRefillReset(quota, time)))
                .Where(item => item.Remaining.HasValue)
                .OrderBy(item => item.Remaining)
                .FirstOrDefault();
            if (soonRefill.Remaining is { } refillIn)
                return compact
                    ? LocalizationManager.Format("workspace.quota_refill_soon",
                        StatusScopeLabel(soonRefill.Quota), (int)Math.Ceiling(refillIn.TotalMinutes))
                    : LocalizationManager.Format("workspace.quota_partial_refill_soon",
                        StatusScopeLabel(soonRefill.Quota), (int)Math.Ceiling(refillIn.TotalMinutes), StatusScopeLabel(remaining));
            return LocalizationManager.Format("workspace.quota_partial_exhausted",
                StatusScopeLabel(exhausted[0]), StatusScopeLabel(remaining));
        }

        if (HasLowQuota(quotas))
            return LocalizationManager.Text("workspace.quota_low");

        return "";
    }

    public static bool HasLowQuota(IReadOnlyList<ProviderQuota> quotas) =>
        quotas.Any(quota => quota.Limit > 0 && quota.Used / quota.Limit >= .8);

    public static bool HasAllQuotasExhausted(IReadOnlyList<ProviderQuota> quotas)
    {
        var usable = quotas.Where(quota => quota.Limit > 0).ToArray();
        return usable.Length > 0 && usable.All(IsQuotaExhausted);
    }

    public static bool IsAccountExhausted(ProviderAccount account, IReadOnlyList<ProviderQuota> quotas) =>
        (account.Provider == AiProvider.Codex && quotas.Any(quota => IsWeeklyQuota(quota) && IsQuotaExhausted(quota))) ||
        (account.Provider == AiProvider.Antigravity && quotas.Any(q => q.WindowDurationSeconds == ProviderQuotaSummary.WeeklyWindow && IsQuotaExhausted(q))) ||
        HasAllQuotasExhausted(quotas);

    private static bool IsQuotaExhausted(ProviderQuota quota) => quota.Limit > 0 && quota.Used >= quota.Limit;

    private static string StatusScopeLabel(ProviderQuota quota) =>
        quota.WindowDurationSeconds.HasValue ? WindowLabel(quota)
        : IsWeeklyQuota(quota) ? LocalizationManager.Text("codex.weekly")
        : ScopeLabel(quota);

    private static bool IsWeeklyQuota(ProviderQuota quota) =>
        string.Equals(quota.Label, "Weekly", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(quota.Label, LocalizationManager.Text("codex.weekly"), StringComparison.OrdinalIgnoreCase);

    private static Label CreateLabel(double fontSize, bool bold = false) => new()
    {
        FontSize = fontSize,
        FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
        LineBreakMode = LineBreakMode.TailTruncation,
        MaxLines = 1,
        VerticalOptions = LayoutOptions.Center,
        HorizontalTextAlignment = TextAlignment.Center,
        VerticalTextAlignment = TextAlignment.Center
    };

    private static BoxView CreateDivider(double y) => new()
    {
        WidthRequest = 1,
        HeightRequest = 9,
        HorizontalOptions = LayoutOptions.Center,
        VerticalOptions = LayoutOptions.Center,
        TranslationY = y,
        IsVisible = false
    };

    private static void SetQuota(WorkspaceArcLabel caption, WorkspaceArcLabel value, BoxView divider,
        ProviderQuota? quota, Color color, bool unavailable, bool showWindow = false)
    {
        var visible = quota is not null && !unavailable && quota.Limit > 0;
        caption.IsVisible = value.IsVisible = divider.IsVisible = visible;
        if (!visible || quota is null)
            return;

        string captionText;
        if (showWindow)
        {
            string window = WindowLabel(quota);
            captionText = string.IsNullOrWhiteSpace(window) ? ScopeLabel(quota) : window;
        }
        else
        {
            captionText = quota.Scope switch
            {
                "non_gemini" => "Other",
                "monthly" => LocalizationManager.Text("workspace.monthly_short"),
                "primary" when string.IsNullOrWhiteSpace(quota.Label) => LocalizationManager.Text("workspace.primary_short"),
                "secondary" when string.IsNullOrWhiteSpace(quota.Label) => LocalizationManager.Text("workspace.secondary_short"),
                _ => ScopeLabel(quota)
            };
        }
        string valueText = quota.Unit == QuotaUnit.Requests
            ? LocalizationManager.Format("workspace.requests_compact", Math.Clamp(quota.Limit - quota.Used, 0, quota.Limit))
            : RemainingLabel(quota);
        caption.Update(captionText, color);
        value.Update(valueText, WorkspaceGaugeDrawable.QuotaColor(quota, AppPalette.Get("TextPrimary")));
    }

    public static string ScopeLabel(ProviderQuota quota) =>
        quota.Label ?? (quota.Scope switch
        {
            "gemini" => "Gemini",
            "non_gemini" => LocalizationManager.Text("workspace.non_gemini"),
            "primary" => LocalizationManager.Text("workspace.primary_quota"),
            "secondary" => LocalizationManager.Text("workspace.secondary_quota"),
            "monthly" => LocalizationManager.Text("workspace.monthly_quota"),
            _ => quota.Scope
        });

    public static string RemainingLabel(ProviderQuota quota, bool unavailable = false)
    {
        if (unavailable || quota.Limit <= 0)
            return "—";

        var remaining = Math.Clamp(quota.Limit - quota.Used, 0, quota.Limit);
        return quota.Unit == QuotaUnit.Requests
            ? LocalizationManager.Format("workspace.requests_left", remaining)
            : remaining is > 0 and < 1 ? "<1%" : $"{remaining:0}%";
    }

    private static Border CreateTag(Label label, Color background, LayoutOptions horizontal, LayoutOptions vertical, Thickness margin) => new()
    {
        Content = label,
        BackgroundColor = background,
        StrokeThickness = 0,
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(4) },
        HorizontalOptions = horizontal,
        VerticalOptions = vertical,
        InputTransparent = true,
        Margin = margin,
        Padding = new Thickness(4, 1)
    };

    private static string ShortPlanLabel(string? value, AiProvider provider)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";

        string label = value.Trim();
        if (provider == AiProvider.Antigravity)
        {
            label = label.Replace("Google AI ", "", StringComparison.OrdinalIgnoreCase)
                .Replace("Antigravity ", "", StringComparison.OrdinalIgnoreCase);
            label = System.Text.RegularExpressions.Regex.Replace(label, "\\s+(quota|plan|tier)$", "",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        }

        return label;
    }

}
