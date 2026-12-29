using static AIUsageMonitor.Views.QuotaDisplay;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    private readonly Grid _cardContent = new() { Margin = new Thickness(CardMetrics.Left, CardMetrics.Vertical, CardMetrics.Right, CardMetrics.Vertical), InputTransparent = true };
    private readonly WorkspaceGaugeDrawable _frame = new();
    private readonly Grid[] _quotaRows = new Grid[CardMetrics.Rows];
    private readonly Label[] _periods = [CreateLabel(CardMetrics.LabelFont, true), CreateLabel(CardMetrics.LabelFont, true)];
    private readonly Label[] _percentages = [CreateLabel(CardMetrics.ValueFont, true), CreateLabel(CardMetrics.ValueFont, true)];
    private readonly Label[] _resets = [CreateLabel(CardMetrics.LabelFont), CreateLabel(CardMetrics.LabelFont)];

    private void CreateCard()
    {
        WidthRequest = CardMetrics.Width;
        HeightRequest = CardMetrics.Height;
        Margin = new Thickness(0, 0, CardMetrics.Spacing, CardMetrics.Spacing);
        var content = _cardContent;
#if MACCATALYST
        _hitArea.Loaded += (_, _) =>
        {
            // A secondary-click recognizer must not hold back the primary button release.
            if (_hitArea.Handler?.PlatformView is UIKit.UIView button && button.GestureRecognizers is { } recognizers)
                foreach (var tap in recognizers.OfType<UIKit.UITapGestureRecognizer>())
                    tap.DelaysTouchesEnded = false;
        };
        CreateHoverBackground();
        Loaded += (_, _) => UpdateSelectionBackground();
        SizeChanged += (_, _) => UpdateSelectionBackground();
        Unloaded += (_, _) => ClearSelectionBackground();
        ConfigureRefreshMotion();
        _gauge.Loaded += (_, _) => UpdateRefillMarks(DateTimeOffset.Now);
        _gauge.SizeChanged += (_, _) => UpdateRefillMarks(DateTimeOffset.Now);
        _gauge.Unloaded += (_, _) => ClearRefillMarks();
#else
        ConfigureWindowsCard();
#endif
        Children.Add(content);
        _name.Margin = new Thickness(4, 0, 40, 0);
        _name.FontSize = CardMetrics.NameFont;
        _name.FontAttributes = FontAttributes.Bold;
        _name.HorizontalTextAlignment = TextAlignment.Start;
        _planText.WidthRequest = -1;
        _planText.FontSize = CardMetrics.LabelFont;
        _planLine.HorizontalOptions = LayoutOptions.Start;
        _planLine.VerticalOptions = LayoutOptions.Start;
        _planLine.Margin = new Thickness(4, 6, 0, 0);
        _statusText.FontSize = CardMetrics.LabelFont;
        _statusText.HorizontalTextAlignment = TextAlignment.Start;
        _statusText.Margin = _name.Margin;
        _gauge.Drawable = _frame;
        _gauge.Margin = 0;
        content.Children.Add(_gauge);
#if WINDOWS
        _readout.Drawable = new WorkspaceGaugeDrawable.Readout(_frame);
        content.Children.Add(_readout);
        _statusText.FontSize = 11;
#endif
        _subscription.IsVisible = false;
        SizePlanTag();
        _planLine.Children.Add(_planTag);
        _planLine.Children.Add(_subscription);
        content.Children.Add(_planLine);
        content.Children.Add(new VerticalStackLayout
        {
            InputTransparent = true, VerticalOptions = LayoutOptions.Center,
#if MACCATALYST
            Margin = new Thickness(0, 0, 0, 12),
#endif
            Spacing = 1, Children = { _name, _statusText }
        });

        // Pair the reset time and percentage on the same baseline at each track's end.
        for (int i = 0; i < CardMetrics.Rows; i++)
        {
            _periods[i].HorizontalTextAlignment = TextAlignment.Start;
            _periods[i].WidthRequest = LocalizationManager.ActiveLanguage == "ko" ? 34 : 53;
            var row = new Grid
            {
                InputTransparent = true, HeightRequest = CardMetrics.RowHeight, VerticalOptions = LayoutOptions.End,
                HorizontalOptions = LayoutOptions.Start,
                WidthRequest = WorkspaceGaugeDrawable.End - 12,
                ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = CardMetrics.ColumnGap
            };
            _resets[i].HorizontalTextAlignment = TextAlignment.Start;
            if (LocalizationManager.ActiveLanguage == "en") _resets[i].FontSize = 13;
#if WINDOWS
            _resets[i].FontAttributes = FontAttributes.Bold;
            _periods[i].WidthRequest = LocalizationManager.ActiveLanguage == "ko" ? 28 : 45;
            _resets[i].FontSize = 11;
#endif
            row.Add(_periods[i]);
            row.Add(_resets[i], 1);
            row.Add(_percentages[i], 2);
            _quotaRows[i] = row;
            content.Children.Add(row);
        }
    }

    internal static Color QuotaInk(ProviderQuota quota, int index) =>
        WorkspaceGaugeDrawable.QuotaColor(quota, AppPalette.Get(index == 0 ? "Success" : "CodexAccent"));

    private Button? _resetAction;
    private int _dueRows;

    private int DueRows(DateTimeOffset now)
    {
        if (_account is not { CanRefresh: true, RequiresSubscription: false }) return 0;
        int rows = 0;
        for (int i = 0; i < Math.Min(CardMetrics.Rows, _quotas.Count); i++)
            if (!_quotas[i].Disabled && _quotas[i].Limit > 0 && _quotas[i].ResetsAt <= now)
                rows |= 1 << i;
        return rows;
    }

    private void UpdateResetAction()
    {
        if (_dueRows == 0)
        {
            if (_resetAction != null) _resetAction.IsVisible = false;
            return;
        }
        if (_resetAction == null)
        {
            _resetAction = new Button
            {
                Style = PlainButtonStyle, Padding = 0, FontSize = CardMetrics.LabelFont, FontAttributes = FontAttributes.Bold,
                MinimumHeightRequest = 0, MinimumWidthRequest = 0, WidthRequest = 112, HeightRequest = CardMetrics.ActionHeight,
                CornerRadius = 10, HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.End
            };
            _resetAction.Clicked += async (_, _) =>
            {
                if (BindingContext is MainPage page && _account is { } account)
                    await page.RefreshWorkspaceAccountAsync(account.Provider, account.Id);
            };
#if WINDOWS
            _resetAction.WidthRequest = 82;
            _resetAction.FontSize = 11;
            var pointer = new PointerGestureRecognizer();
            pointer.PointerEntered += (_, _) => _resetAction.BackgroundColor = AppPalette.Get("WorkspaceSelection");
            pointer.PointerExited += (_, _) => _resetAction.BackgroundColor = AppPalette.Get("ResetButtonSurface");
            _resetAction.GestureRecognizers.Add(pointer);
#endif
            Children.Add(_resetAction);
        }
        int row = _dueRows == 2 ? 1 : 0;
        double bottom = _dueRows == 3 ? (_quotaRows[0].Margin.Bottom + _quotaRows[1].Margin.Bottom) / 2
            : _quotaRows[row].Margin.Bottom;
        _resetAction.Margin = new Thickness(CardMetrics.Left + CardMetrics.RowInset + CardMetrics.ColumnGap +
            _periods[row].WidthRequest, 0, 0, CardMetrics.Vertical + (CardMetrics.RowHeight - CardMetrics.ActionHeight) / 2 + bottom);
        _resetAction.Text = LocalizationManager.Text("workspace.refresh_due_mac");
        _resetAction.TextColor = AppPalette.Get("CodexAccent");
        _resetAction.BackgroundColor = AppPalette.Get("ResetButtonSurface");
#if MACCATALYST
        _resetAction.IsVisible = !_cardInfoHidden;
#else
        _resetAction.IsVisible = _quotaRows[row].Opacity > 0;
#endif
        SemanticProperties.SetDescription(_resetAction, LocalizationManager.Text("workspace.refresh_account"));
    }

    // Warning, exhaustion, unavailable and reset states retain their normal
    // semantic colours. Only healthy quota rows carry the plan signature.
    private Color? PlanInk(int index) =>
        WorkspaceGaugeDrawable.Band(_quotas[index]) == WorkspaceGaugeDrawable.QuotaBand.Normal
            ? index == 0 ? _planShort : _planLong : null;

    private Color GaugeFill(int index) => PlanInk(index) ?? AppPalette.Get(WorkspaceGaugeDrawable.Band(_quotas[index]) switch
    {
        WorkspaceGaugeDrawable.QuotaBand.Exhausted => "Danger",
        WorkspaceGaugeDrawable.QuotaBand.Warning => _selected ? "SelectedGaugeWarning" : "GaugeFillWarning",
        WorkspaceGaugeDrawable.QuotaBand.Medium => _selected ? "SelectedGaugeMedium" : "GaugeFillMedium",
        _ when index == 0 => _selected ? "SelectedGaugeShort" : "GaugeFillShort",
        _ => _selected ? "SelectedGaugeLong" : "GaugeFillLong"
    });

    private void UpdateCard() => UpdateCard(DateTimeOffset.Now);

    private void UpdateCard(DateTimeOffset now)
    {
        _dueRows = DueRows(now);
        var previous = _frame.Meters;
        _frame.Meters = new WorkspaceGaugeDrawable.Meter[Math.Min(CardMetrics.Rows, _quotas.Count)];
        for (int i = 0; i < CardMetrics.Rows; i++)
        {
            bool visible = i < _frame.Meters.Length;
            _quotaRows[i].IsVisible = visible;
            if (!visible) continue;
            // A single limit always uses the outer track.
            int offset = WorkspaceGaugeDrawable.Inset + (_frame.Meters.Length - 1 - i) * WorkspaceGaugeDrawable.Gap - CardMetrics.RowHeight / 2;
            _quotaRows[i].Margin = new Thickness(CardMetrics.RowInset, 0, 0, offset);
            var quota = _quotas[i];
            bool due = (_dueRows & (1 << i)) != 0;
            _resets[i].IsVisible = _percentages[i].IsVisible = !due;
            bool unavailable = due || _error || quota.Limit <= 0;
            float fraction = unavailable ? 0 : (float)Math.Clamp(1 - quota.Used / quota.Limit, 0, 1);
            var ink = due ? AppPalette.Get("CodexAccent") : unavailable ? AppPalette.Get("TextMuted") :
                PlanInk(i) ?? QuotaInk(quota, i);
            var track = due ? AppPalette.Get("GaugeResetTrack") : !unavailable && fraction == 0
                ? AppPalette.Get("GaugeExhaustedTrack") : null;
            // Light mode needs deeper ink for small text than for a solid track.
            var fill = unavailable ? ink : GaugeFill(i);
            _frame.Meters[i] = new(fraction, fill, track);
            _periods[i].Text = QuotaDisplay.Period(quota);
            _percentages[i].Text = RemainingLabel(quota, _error, _quotas);
            _periods[i].TextColor = _percentages[i].TextColor = ink;
            _resets[i].TextColor = !unavailable && QuotaPolicy.IsQuotaExhausted(quota) ? ink : AppPalette.Get("TextSecondary");
        }
        UpdateResetAction();
        UpdateRefillMarks(now);
        AnimateQuotaChange(previous);
#if MACCATALYST
        if (_selected) UpdateSelectionBackground();
#endif
        UpdateCardHighlight();
    }

    private bool UpdateCountdowns(DateTimeOffset now)
    {
        bool changed = _dueRows != DueRows(now);
        if (changed)
        {
            UpdateCard(now);
            _gauge.Invalidate();
        }
        else UpdateRefillMarks(now);
        for (int i = 0; i < _frame.Meters.Length; i++)
        {
            var quota = _quotas[i];
            string text = QuotaDisplay.Countdown(_account!, _quotas, quota, now);
            if (_resets[i].Text == text) continue;
            _resets[i].Text = text;
            changed = true;
        }
        return changed;
    }

    private bool _selectedGauge;

    private void UpdateCardHighlight()
    {
        _cardContent.Opacity = _pressed ? .72 : 1;
        var track = AppPalette.Get(_selected ? "SelectedGaugeTrack" : "GaugeTrack");
        if (_selectedGauge != _selected || _frame.EmptyTrack != track)
        {
            _selectedGauge = _selected;
            _frame.EmptyTrack = track;
            for (int i = 0; i < _frame.Meters.Length; i++)
            {
                var meter = _frame.Meters[i];
                if (meter.Remaining > 0)
                    _frame.Meters[i] = meter with { Ink = GaugeFill(i) };
            }
            _gauge.Invalidate();
        }
        if (_selected != (_selectionBackground != null)) UpdateSelectionBackground();
        UpdateHoverBackground();
        _name.TextColor = AppPalette.Get(!_selected && (_pressed || _hover) ? "Accent" : "TextPrimary");
    }

    internal void ApplyMotionPreference()
    {
#if WINDOWS
        if (_motionPaused) return;
#endif
        if (ReduceCardMotion)
        {
            this.AbortAnimation(Fill);
            _frame.Previous = null;
        }
#if MACCATALYST
        UpdateRefillMarks(DateTimeOffset.Now);
        if (_refreshPhase != RefreshPhase.Idle) ResumeRefreshMotion();
        if (_mist.Active)
        {
            _mist.Active = false;
            UpdateHoverBackground();
        }
        _gauge.Invalidate();
#else
        UpdateGaugeMotion();
        if (_refreshPhase != RefreshPhase.Idle) PaintRefresh();
        else UpdateHoverBackground();
        InvalidateGauge();
#endif
    }

    private static bool ReduceCardMotion =>
#if MACCATALYST
        UIKit.UIAccessibility.IsReduceMotionEnabled;
#else
        !CardMotion.Enabled;
#endif

    private void AnimateQuotaChange(WorkspaceGaugeDrawable.Meter[] previous)
    {
        if (previous.Length != _frame.Meters.Length || _error || !IsLoaded || ReduceCardMotion)
        {
            this.AbortAnimation(Fill);
            _frame.Previous = null;
            return;
        }
        bool changed = false;
        for (int i = 0; i < previous.Length; i++)
            changed |= previous[i].Remaining != _frame.Meters[i].Remaining;
        if (!changed) return;
        this.AbortAnimation(Fill);
        _frame.Previous = previous;
        _frame.Progress = 0;
        new Animation(t =>
        {
            _frame.Progress = (float)t;
            _gauge.Invalidate();
        }).Commit(this, Fill, rate: 16, length: CardMotion.FillMs, easing: Easing.CubicOut,
            finished: (_, _) => _frame.Previous = null);
    }
}
