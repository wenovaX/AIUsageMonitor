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

    partial void AttachReadout();
    partial void RefreshSelectedSurface();

    // Native renderers use the same three stops and meter light positions.
    // Catalyst can layer translucent glass over its tint, WinUI composites the stops.
    private readonly record struct SelectionGlass(Color? Underlay, Color Start, Color Middle, Color End, float TrackAlpha)
    {
        internal static SelectionGlass For(WorkspaceProviderIdentity provider)
        {
            if (AppPalette.IsLight)
            {
                var ink = provider.ShortArc;
                return new(provider.DrawerTint, ink.WithAlpha(.18f), ink.WithAlpha(.025f), ink.WithAlpha(.10f), .10f);
            }
            var surface = AppPalette.Get("Surface");
            return new(null, provider.DrawerTint, surface.WithAlpha(.94f), surface.WithAlpha(.68f), .062f);
        }

        internal static double TrackY(int count, int index) => count == 1 ? .5 : index == 0 ? .15 : .85;
    }

    private void CreateCard()
    {
        WidthRequest = CardMetrics.Width;
        HeightRequest = CardMetrics.Height;
        Margin = new Thickness(0, 0, CardMetrics.Spacing, CardMetrics.Spacing);
        var content = _cardContent;
        TilePlatform.ConfigureLayers();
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
        AttachReadout();
        _subscription.IsVisible = false;
        SizePlanTag();
        _planLine.Children.Add(_planTag);
        _planLine.Children.Add(_subscription);
        content.Children.Add(_planLine);
        content.Children.Add(new VerticalStackLayout
        {
            InputTransparent = true, VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(0, 0, 0, NameBottomInset),
            Spacing = 1, Children = { _name, _statusText }
        });

        // Pair the reset time and percentage on the same baseline at each track's end.
        for (int i = 0; i < CardMetrics.Rows; i++)
        {
            _periods[i].HorizontalTextAlignment = TextAlignment.Start;
            var row = new Grid
            {
                InputTransparent = true, HeightRequest = CardMetrics.RowHeight, VerticalOptions = LayoutOptions.End,
                HorizontalOptions = LayoutOptions.Start,
                WidthRequest = WorkspaceGaugeDrawable.End - 12,
                ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = CardMetrics.ColumnGap
            };
            _resets[i].HorizontalTextAlignment = TextAlignment.Start;
            TilePlatform.ConfigureQuotaRow(_periods[i], _resets[i]);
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
    private int _expiredRows;

    private int ExpiredRows(DateTimeOffset now)
    {
        int rows = 0;
        for (int i = 0; i < Math.Min(CardMetrics.Rows, _quotas.Count); i++)
            if (QuotaDisplay.IsResetDue(_quotas[i], now))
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
                Style = PlainButtonStyle, Padding = 0, FontAttributes = FontAttributes.Bold,
                MinimumHeightRequest = 0, MinimumWidthRequest = 0, HeightRequest = CardMetrics.ActionHeight,
                CornerRadius = 10, HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.End
            };
            _resetAction.Clicked += async (_, _) =>
            {
                if (BindingContext is MainPage page && _account is { } account)
                    await page.RefreshWorkspaceAccountAsync(account.Provider, account.Id, RefreshSource.ResetDue);
            };
            TilePlatform.ConfigureResetButton(_resetAction);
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
        _resetAction.IsVisible = TilePlatform.CanShowReset(row);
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
        // Observed accounts cannot refresh manually, but their old readings still expire.
        _expiredRows = ExpiredRows(now);
        _dueRows = _account is { CanRefresh: true, RequiresSubscription: false } ? _expiredRows : 0;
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
            bool due = (_expiredRows & (1 << i)) != 0;
            _resets[i].IsVisible = _percentages[i].IsVisible = (_dueRows & (1 << i)) == 0;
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
            _percentages[i].Text = RemainingLabel(quota, now, _error, _quotas);
            _periods[i].TextColor = _percentages[i].TextColor = ink;
            _resets[i].TextColor = !unavailable && QuotaPolicy.IsQuotaExhausted(quota) ? ink : AppPalette.Get("TextSecondary");
        }
        UpdateResetAction();
        UpdateRefillMarks(now);
        AnimateQuotaChange(previous);
        RefreshSelectedSurface();
        UpdateCardHighlight();
    }

    private bool UpdateCountdowns(DateTimeOffset now)
    {
        bool changed = _expiredRows != ExpiredRows(now);
        if (changed)
        {
            UpdateCard(now);
            _gauge.Invalidate();
        }
        else UpdateRefillMarks(now);
        for (int i = 0; i < _frame.Meters.Length; i++)
        {
            var quota = _quotas[i];
            string text = QuotaDisplay.Countdown(_account!, _quotas, quota, now, compact: true);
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

    internal void ApplyMotionPreference() => TilePlatform.ApplyMotionPreference();

    private void StopFillIfReduced()
    {
        if (!ReduceCardMotion) return;
        this.AbortAnimation(Fill);
        _frame.Previous = null;
    }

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
