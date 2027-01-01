using static AIUsageMonitor.Views.QuotaDisplay;
using static AIUsageMonitor.Services.QuotaPolicy;
using AIUsageMonitor.Localization;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile : Grid, IWorkspaceTilePlatform
{
    private IWorkspaceTilePlatform TilePlatform => this;
    private string? _refreshMessage;
    partial void PrepareTheme();
    partial void UpdateReadout(ProviderDescriptor provider);

    private static readonly Style PlainButtonStyle = new(typeof(Button));
    private readonly GraphicsView _gauge = new() { Margin = new Thickness(2, 5, 2, 4), InputTransparent = true };
    private readonly Label _name = CreateLabel(12);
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
    private readonly Border _planTag;
    private readonly HorizontalStackLayout _planLine = new() { Spacing = 4, InputTransparent = true };
    private readonly Label _subscription = CreateLabel(SubscriptionFont, true);
    private string? _subscriptionDetail;
    private ProviderAccount? _account;
    private string _description = "";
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
        _planTag = CreatePlanTag(_planText);
        _hitArea.Clicked += (_, _) => selected();
        _hitArea.Pressed += (_, _) => { _pressed = true; UpdateFeedback(); };
        _hitArea.Released += (_, _) => { _pressed = false; UpdateFeedback(); };
        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += (_, _) =>
        {
            _hover = true;
            UpdateFeedback();
            if (_refreshMessage != null)
                ToolTipProperties.SetText(_hitArea, SemanticProperties.GetDescription(_hitArea));
        };
        pointer.PointerExited += (_, _) => { _hover = false; _pressed = false; UpdateFeedback(); };
        _hitArea.GestureRecognizers.Add(pointer);
        var contextTap = new TapGestureRecognizer { Buttons = ButtonsMask.Secondary };
        contextTap.Tapped += (_, e) => openMenu(e);
        _hitArea.GestureRecognizers.Add(contextTap);
        CreateCard();
        Children.Add(_hitArea);
        ApplyTheme();
    }

    internal void ApplyTheme()
    {
        PrepareTheme();
        _name.TextColor = AppPalette.Get("TextPrimary");
        if (_account is { } account)
        {
            ApplyPlanColors(account.Tier);
            ApplyGaugeColors(account.Descriptor);
            ApplyStatusColor(account);
            if (_refreshPhase != RefreshPhase.Idle && IsLoaded)
                TilePlatform.RedrawRefresh();
            if (UpdateSubscription(DateTimeOffset.Now)) UpdateDescription();
        }
    }

    private Color? _planShort, _planLong;

    // Resolve tier styling on bind/theme changes. No brushes or colour lookups
    // are needed while rendering a track or advancing its animations.
    private void ApplyPlanColors(ProviderPlanTier tier)
    {
        string prefix = $"Plan{tier}";
        bool paid = ProviderPlans.IsPaid(tier);
        _planShort = paid ? AppPalette.Get(prefix + "Short") : null;
        _planLong = paid ? AppPalette.Get(prefix + "Long") : null;
        _frame.PlanWeight = tier switch
        {
            ProviderPlanTier.ProLite => .35f,
            ProviderPlanTier.Pro or ProviderPlanTier.Business => .65f,
            ProviderPlanTier.ProMax or ProviderPlanTier.Ultra or ProviderPlanTier.Enterprise => 1.1f,
            _ => 0
        };

        var surface = AppPalette.Get(prefix + "Surface");
        _planText.TextColor = AppPalette.Get(prefix + "Text");
        if (tier is ProviderPlanTier.ProLite or ProviderPlanTier.Pro or ProviderPlanTier.ProMax
            or ProviderPlanTier.Ultra or ProviderPlanTier.Enterprise)
        {
            var gleam = AppPalette.Get(prefix + "Gleam");
            _planTag.Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(surface, 0), new(gleam, .32f), new(surface, .38f),
                new(surface, .63f), new(gleam, .95f), new(surface, 1)
            }, new Point(0, 0), new Point(1, .65));
        }
        else _planTag.Background = new SolidColorBrush(surface);
    }

    private void ApplyGaugeColors(ProviderDescriptor provider)
    {
        UpdateReadout(provider);
        UpdateCard();
        _gauge.Invalidate();
    }

    private void ApplyStatusColor(ProviderAccount account)
    {
        _statusText.TextColor = AppPalette.Get(account.HasError || _quotas.Count == 0 ? "Warning" : "Danger");
    }

    public void Update(ProviderAccount account, string name, IReadOnlyList<ProviderQuota> quotas, bool isSelected, DateTimeOffset now)
    {
        bool quotaChanged = _provider != account.Provider || _error != account.HasError ||
            _account?.RequiresSubscription != account.RequiresSubscription || _account?.CanRefresh != account.CanRefresh ||
            !_quotas.SequenceEqual(quotas);
        string planDisplay = ProviderPlans.Badge(account.Provider, account.PlanDisplay);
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
        _gauge.IsVisible = account.ApiMetrics is null;
        _planText.Text = planDisplay;
        _planTag.IsVisible = !string.IsNullOrWhiteSpace(_planText.Text) && _planText.Text != "—";
        if (planChanged)
            ApplyPlanColors(account.Tier);
        if (quotaChanged || apiChanged || planChanged)
        {
            _provider = account.Provider;
            _quotas = quotas;
            _error = account.HasError;
            ApplyGaugeColors(account.Descriptor);
        }
        SetSelected(isSelected);
        UpdateRefreshState(account.IsRefreshing, account.IsRefreshQueued, account.HasError);
        _description = string.Join(", ", new[] { account.Descriptor.Label, name, account.PlanDisplay ?? "" }
            .Append(account.ApiMetrics is { } metrics ? $"{metrics.Label} {metrics.Value}" : "")
            .Where(part => part.Length > 0));
        if (!UpdateResetCue(now))
            UpdateDescription();
    }

    public bool UpdateResetCue(DateTimeOffset now)
    {
        bool statusChanged = UpdateStatus(now);
        bool subscriptionChanged = UpdateSubscription(now);
        if (!UpdateCountdowns(now) && !statusChanged && !subscriptionChanged) return false;
        UpdateDescription();
        return true;
    }

    private bool UpdateSubscription(DateTimeOffset now)
    {
        var display = SubscriptionDisplay.For(_account, now);
        if (display is { } value) _subscription.TextColor = value.Ink;
        if (_subscriptionDetail == display?.Detail && _subscription.Text == display?.Badge) return false;
        _subscriptionDetail = display?.Detail;
        _subscription.Text = display?.Badge;
        _subscription.IsVisible = display.HasValue;
        SizePlanTag();
        return true;
    }

    // Reserve the expiry label and the rounded end of the upper track.
    private void SizePlanTag() => TilePlatform.SizePlanTag(_subscription.IsVisible);

    private bool UpdateStatus(DateTimeOffset now)
    {
        if (_account is null)
            return false;

        string status = _error || _account.RequiresSubscription || _quotas.Count == 0
            ? GetStatus(_account, _quotas, now, compact: true) : "";
        if (_statusText.Text == status)
            return false;

        _statusText.Text = status;
        ApplyStatusColor(_account);
        _statusText.IsVisible = status.Length != 0;
        return true;
    }

    private void UpdateDescription(bool phaseOnly = false)
    {
        var status = _statusText.Text ?? "";
        string description = status.Length > 0 ? $"{_description}, {status}" : _description;
        var refreshMessage = _refreshMessage;
        if (refreshMessage != null) description += $", {LocalizationManager.Text(refreshMessage)}";
        for (int i = 0; i < _frame.Meters.Length; i++)
            description += ", " + DescribeWindow(_quotas[i], _percentages[i].Text ?? "", _resets[i].Text ?? "");
        if (_subscriptionDetail != null) description += $", {_subscriptionDetail}";
        SemanticProperties.SetDescription(_hitArea, description);
        // Update accessibility immediately, but defer expensive UIKit tooltip changes until hover.
        if (phaseOnly && !_hover && refreshMessage != null) return;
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

    private int LimitingMeter()
    {
        // A second limit can block use even if the first still has capacity.
        int limiting = -1;
        if (_hover && !_error && _account?.RequiresSubscription == false)
        {
            for (int i = 0; i < _frame.Meters.Length; i++)
                if ((_expiredRows & (1 << i)) == 0 && _quotas[i].Limit > 0 && (limiting < 0 ||
                    _frame.Meters[i].Remaining < _frame.Meters[limiting].Remaining))
                    limiting = i;
        }

        return limiting;
    }

    internal (Color Outer, Color? Inner) RefreshColors()
    {
        var meters = _frame.Meters;
        return (meters.Length > 0 ? meters[^1].Ink : AppPalette.Get("Accent"),
            meters.Length == 2 ? meters[0].Ink : null);
    }

    private void UpdateFeedback() => UpdateCardHighlight();

    internal void UpdateRefreshState(bool refreshing, bool queued, bool failed, bool canceled = false)
    {
        var phase = refreshing ? RefreshPhase.Running : queued ? RefreshPhase.Queued : RefreshPhase.Idle;
        if (phase == _refreshPhase)
            return;

        bool wasRunning = _refreshPhase == RefreshPhase.Running;
        _refreshPhase = phase;
        int version = ++_refreshFeedbackVersion;
        bool completed = phase == RefreshPhase.Idle && wasRunning && !canceled;
        _refreshMessage = _refreshPhase switch
        {
            RefreshPhase.Queued => "workspace.card_queued",
            RefreshPhase.Running => "workspace.refreshing",
            _ when completed => failed ? "workspace.refresh_failed" : "workspace.refresh_complete",
            _ => null
        };
        UpdateDescription(phaseOnly: true);
        TilePlatform.ShowRefresh(completed, failed, version);
    }

    public static string GetStatus(ProviderAccount account, IReadOnlyList<ProviderQuota> quotas, DateTimeOffset? now = null, bool compact = false)
    {
        if (account.HasCredentialConflict)
            return LocalizationManager.Text("workspace.login_conflict");
        if (account.ApiMetrics is not null)
            return account.HasError ? LocalizationManager.Text("api_projects.unavailable") : "";

        if (RequiresAgyLink && account.Provider == AiProvider.Antigravity && quotas.Count == 0 && !account.AgyLinked)
            return LocalizationManager.Text("workspace.agy_required");
        if (account.HasError)
            return LocalizationManager.Text("workspace.account_issue");
        if (account.RequiresSubscription)
            return LocalizationManager.Text("codex.subscription_required");
        if (quotas.Count == 0)
            return LocalizationManager.Text("workspace.quota_pending");

        var asOf = now ?? DateTimeOffset.Now;
        var usable = quotas.Where(quota => quota.Limit > 0 && !IsResetDue(quota, asOf)).ToArray();
        var exhausted = usable.Where(IsQuotaExhausted).ToArray();
        if (account.Provider == AiProvider.Antigravity && usable.Any(q => IsWeeklyQuota(q) && IsQuotaExhausted(q)))
            return LocalizationManager.Format("workspace.quota_windows_exhausted", string.Join(" · ", exhausted.Select(StatusScopeLabel)));
        if (account.Provider == AiProvider.Codex && usable.Any(quota => IsWeeklyQuota(quota) && IsQuotaExhausted(quota)))
            return LocalizationManager.Text("workspace.quota_exhausted");
        if (usable.Length > 0 && exhausted.Length == usable.Length)
        {
            var soonRefill = exhausted
                .Select(quota => (Quota: quota, Remaining: ProviderQuotaSummary.TimeUntilRefillReset(quota, asOf)))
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
            var soonRefill = exhausted
                .Select(quota => (Quota: quota, Remaining: ProviderQuotaSummary.TimeUntilRefillReset(quota, asOf)))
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

        if (HasLowQuota(usable))
            return LocalizationManager.Text("workspace.quota_low");

        return "";
    }

    private static string StatusScopeLabel(ProviderQuota quota) =>
        quota.WindowDurationSeconds.HasValue ? WindowLabel(quota)
        : IsWeeklyQuota(quota) ? LocalizationManager.Text("codex.weekly")
        : ScopeLabel(quota);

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

    private static Border CreatePlanTag(Label label) => new()
    {
        Content = label,
        StrokeThickness = 0,
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(4) },
        HorizontalOptions = LayoutOptions.Center,
        VerticalOptions = LayoutOptions.Center,
        InputTransparent = true,
        Padding = new Thickness(4, 1)
    };

    internal WorkspaceOverviewRow? Row { get; set; }

    internal void Recycle()
    {
        // Invalidate delayed check/fade callbacks before binding a different account.
        _refreshFeedbackVersion++;
        _refreshPhase = RefreshPhase.Idle;
        _refreshMessage = null;
        TilePlatform.ResetEffects();
        _selected = false;
        _account = null;
        _provider = null;
        _quotas = [];
        _frame.Meters = [];
        Row = null;
        _name.Text = _description = "";
        foreach (var label in _resets) label.Text = "";
        foreach (var label in _percentages) label.Text = "";
        _statusText.Text = _planText.Text = "";
        _statusText.IsVisible = false;
        _dueRows = _expiredRows = 0;
        if (_resetAction != null) _resetAction.IsVisible = false;
        ToolTipProperties.SetText(_hitArea, "");
        SemanticProperties.SetDescription(_hitArea, "");
    }
}
