using AIUsageMonitor.Services;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Maui.Controls.Shapes;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    private const string Fill = "quota.fill";
    private readonly GraphicsView _readout = new() { InputTransparent = true };
    private readonly Border _surface = CardLayer();
    private readonly Image _mist = new() { Aspect = Aspect.Fill, InputTransparent = true, Opacity = 0 };
    private WriteableBitmap? _texture;
    private const string MistAnimation = "CardMist";
    internal GaugeClock? Clock { get; set; }
    private long _nextFrame;
    private int _frameInterval;

    // One clock per workspace. Only animated gauges in the viewport register.
    internal sealed class GaugeClock
    {
        private readonly HashSet<WorkspaceGaugeTile> _active = [];
        private readonly IDispatcherTimer _timer;
        private readonly long _start = Environment.TickCount64;

#if DOCUMENTATION_PREVIEW
        internal bool IsRunning => _timer.IsRunning;
#endif

        internal GaugeClock(IDispatcher dispatcher)
        {
            _timer = dispatcher.CreateTimer();
            _timer.Interval = Cadence;
            _timer.Tick += (_, _) =>
            {
                if (!CardMotion.Enabled)
                {
                    _timer.Stop();
                    foreach (var tile in _active)
                    {
                        tile._frame.StopMotion();
                        tile.InvalidateGauge();
                    }
                    _active.Clear();
                    return;
                }
                long elapsed = Environment.TickCount64 - _start;
                long earliest = long.MaxValue;
                foreach (var tile in _active)
                {
                    if (elapsed >= tile._nextFrame)
                    {
                        var frame = tile._frame;
                        tile._nextFrame = elapsed + frame.Advance(elapsed / 1000d, tile._frameInterval);
                        if (frame.RedrawTrack) tile._gauge.Invalidate();
                        if (frame.RedrawReadout) tile._readout.Invalidate();
                    }
                    earliest = Math.Min(earliest, tile._nextFrame);
                }
                if (_active.Count > 0)
                    Schedule(earliest - elapsed > 64 ? TimeSpan.FromMilliseconds(earliest - elapsed) : Cadence);
            };
        }

        private static readonly TimeSpan Cadence = TimeSpan.FromMilliseconds(32);

        private void Schedule(TimeSpan delay)
        {
            if (_timer.Interval != delay)
            {
                _timer.Stop();
                _timer.Interval = delay;
            }
            if (!_timer.IsRunning) _timer.Start();
        }

        internal void Register(WorkspaceGaugeTile tile)
        {
            tile._nextFrame = 0;
            _active.Add(tile);
            Schedule(Cadence);
        }

        internal void Remove(WorkspaceGaugeTile tile)
        {
            if (_active.Remove(tile) && _active.Count == 0) _timer.Stop();
        }
    }
    private float _phase;
    private readonly Grid _refreshLayer = new() { InputTransparent = true, IsClippedToBounds = true };
    private RefreshPaint? _refreshPaint;
    private Color? _hoverTint;
    private float _hoverRemaining;
    private bool _hoverAnimating, _hoverLight;
    private Border[]? _trackLights;
    private Brush? _selectionBackground;
    private readonly Label _service = CreateLabel(11, true);
    private Grid? _apiFooter;
    private Label? _apiValue, _apiLabel;
    private bool _grouped;

    private static Border CardLayer() => new()
    {
        InputTransparent = true, StrokeThickness = 0,
        StrokeShape = new RoundRectangle { CornerRadius = CardMetrics.CornerRadius }
    };

    private void InvalidateGauge()
    {
        _gauge.Invalidate();
        _readout.Invalidate();
    }

    private void ConfigureWindowsCard()
    {
        Loaded += (_, _) =>
        {
            if (_refreshPhase != RefreshPhase.Idle) PaintRefresh();
        };
        _gauge.Loaded += (_, _) => UpdateGaugeMotion();
        _gauge.Unloaded += (_, _) => Clock?.Remove(this);
        Children.Add(_surface);
        Children.Add(_mist);
        Children.Add(_refreshLayer);
        _service.HorizontalOptions = LayoutOptions.Start;
        _service.VerticalOptions = LayoutOptions.Start;
        _service.Margin = new Thickness(4, 1, 0, 0);
        _service.MaximumWidthRequest = 94;
        _cardContent.Children.Add(_service);
        Unloaded += (_, _) =>
        {
            PauseEffects();
            _texture = null;
        };
    }

    internal void SetGrouping(bool grouped)
    {
        if (_grouped == grouped) return;
        _grouped = grouped;
        if (_account != null) UpdateWindowsIdentity(_account.Descriptor);
    }

    private void UpdateWindowsIdentity(ProviderDescriptor provider)
    {
        var identity = WorkspaceProviderIdentity.For(provider);
        _service.Text = $"{identity.Mark}  {provider.Label}";
        _service.TextColor = identity.ShortArc;
        var api = _account?.ApiMetrics;
        UpdateApiFooter(api, identity.ShortArc);
        _service.IsVisible = !_grouped || api != null || !_planTag.IsVisible;
        _planLine.Margin = new Thickness(4, _service.IsVisible ? 16 : 5, 0, 0);
        if (_name.Parent is VerticalStackLayout heading)
            heading.Margin = new Thickness(0, 0, 0, _service.IsVisible ? 0 : NameBottomInset);
        SizePlanTag();
        _service.FontSize = api == null ? 11 : 12;
        _service.Margin = api == null ? new Thickness(4, 1, 0, 0) : new Thickness(9, 7, 11, 0);
        _service.MaximumWidthRequest = api == null ? 94 : 186;
        _name.Margin = _statusText.Margin = api == null ? new Thickness(4, 0, 40, 0) : new Thickness(9, 0, 11, 0);
        _frame.RefillInk = AppPalette.Get("GaugeRefill");
        _frame.DigitBackground = AppPalette.Get("Canvas");
    }

    private void UpdateApiFooter(ApiCardMetrics? api, Color accent)
    {
        if (api == null)
        {
            if (_apiFooter != null) _apiFooter.IsVisible = false;
            return;
        }
        if (_apiFooter == null)
        {
            _apiLabel = CreateLabel(12);
            _apiLabel.HorizontalTextAlignment = TextAlignment.Start;
            _apiLabel.LineBreakMode = LineBreakMode.WordWrap;
            _apiLabel.MaxLines = 2;
            _apiValue = CreateLabel(17, true);
            _apiValue.HorizontalTextAlignment = TextAlignment.End;
            _apiValue.MaximumWidthRequest = 104;
            _apiFooter = new Grid
            {
                VerticalOptions = LayoutOptions.End, Margin = new Thickness(9, 0, 11, 5),
                ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
                ColumnSpacing = 6, HeightRequest = 30, InputTransparent = true
            };
            _apiFooter.Add(_apiLabel);
            _apiFooter.Add(_apiValue, 1);
            _cardContent.Children.Add(_apiFooter);
        }
        _apiFooter.IsVisible = true;
        _apiFooter.Opacity = _name.Opacity;
        _apiLabel!.Text = api.CardLabel ?? api.Label;
        _apiLabel.TextColor = AppPalette.Get("TextSecondary");
        _apiValue!.Text = api.Value;
        _apiValue.FontSize = api.Value.Length switch { > 12 => 11, > 8 => 13, > 5 => 15, _ => 17 };
        _apiValue.TextColor = accent;
    }

    private const string SelectionFade = "quota.selection";

    private void StopSelectionFade()
    {
        _surface.AbortAnimation(SelectionFade);
        _surface.Opacity = 1;
    }

    private void UpdateSelectionBackground()
    {
        bool entering = _selectionBackground == null;
        if (!_selected && entering && _surface.Background == null && _account?.ApiMetrics == null) return;
        StopSelectionFade();
        _selectionBackground = _surface.Background = null;
        if (_trackLights != null)
            foreach (var light in _trackLights) light.IsVisible = false;
        if (_account is not { } account) return;
        var identity = WorkspaceProviderIdentity.For(account.Descriptor);
        if (!_selected)
        {
            if (account.ApiMetrics != null)
                _surface.Background = new SolidColorBrush(identity.DrawerTint.WithAlpha(.55f));
            return;
        }

        var glass = SelectionGlass.For(identity);
        Color Composite(Color ink)
        {
            if (glass.Underlay is not { } tint) return ink;
            return new Color(tint.Red + (ink.Red - tint.Red) * ink.Alpha,
                tint.Green + (ink.Green - tint.Green) * ink.Alpha,
                tint.Blue + (ink.Blue - tint.Blue) * ink.Alpha);
        }
        _surface.Background = _selectionBackground = new LinearGradientBrush(new GradientStopCollection
        {
            new(Composite(glass.Start), 0), new(Composite(glass.Middle), .5f), new(Composite(glass.End), 1)
        }, new Point(0, 0), new Point(.85, 1));

        if (_frame.Meters.Length > 0 && _trackLights == null)
        {
            var layer = new Grid { InputTransparent = true };
            _trackLights = [CardLayer(), CardLayer()];
            foreach (var light in _trackLights) layer.Add(light);
            _surface.Content = layer;
        }
        for (int i = 0; i < _frame.Meters.Length; i++)
        {
            var ink = _frame.Meters[i].Ink;
            var light = _trackLights![i];
            light.IsVisible = true;
            light.Background = new RadialGradientBrush
            {
                Center = new Point(.94, SelectionGlass.TrackY(_frame.Meters.Length, i)),
                Radius = .59,
                GradientStops = new GradientStopCollection
                {
                    new(ink.WithAlpha(glass.TrackAlpha), 0), new(ink.WithAlpha(0), 1)
                }
            };
        }
        if (!entering || !IsLoaded || _motionPaused || !CardMotion.Enabled) return;
        _surface.Opacity = .45;
        new Animation(t => _surface.Opacity = t, .45, 1).Commit(_surface, SelectionFade,
            16, (uint)(1000 * CardMotion.Selection), Easing.SinOut);
    }

#if DOCUMENTATION_PREVIEW
    internal void CheckPlanBounds()
    {
        if (_planTag.IsVisible && _gauge.IsVisible && _planLine.Bounds.Right > WorkspaceGaugeDrawable.Start - 3)
            throw new InvalidOperationException("Plan badge reached the gauge.");
        if (_planTag.IsVisible && _planText.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.TextBlock { IsTextTrimmed: true })
            throw new InvalidOperationException("Plan text was truncated.");
    }

    internal async Task CaptureGlowAsync()
    {
        var root = (Microsoft.UI.Xaml.FrameworkElement)Handler!.PlatformView!;
        var original = _frame.GlowPhases.ToArray();
        var bounds = Bounds;
        try
        {
            // Sample each visual band from the same real tile, with a fixed preview clock.
            foreach (int minutes in new[] { 5760, 120, 42, 5 })
            {
                int index = minutes == 5760 ? 1 : 0;
                var now = _quotas[index].ResetsAt!.Value.AddMinutes(-minutes);
                UpdateCountdowns(now);
                Clock?.Remove(this);
                _frame.Advance(.001, int.MaxValue);
                for (int frame = 0; frame <= 25; frame++)
                {
                    _frame.GlowPhases[index] = frame * .04 / _frame.Marks[index].Cue.Cycle;
                    _frame.GlowPhases[1 - index] = .5;
                    InvalidateGauge();
                    await Task.Delay(65);
                    if (Bounds != bounds) throw new InvalidOperationException("Glow moved the card.");
                    await DocumentationPreview.CaptureAsync(root, $"Glow-{minutes}-{frame:D2}");
                }
            }
        }
        finally
        {
            UpdateCountdowns(DateTimeOffset.Now);
            original.CopyTo(_frame.GlowPhases, 0);
            _frame.StopMotion();
            UpdateGaugeMotion();
        }
    }

    internal void SetPreviewHover(bool hover, bool pressed = false)
    {
        _hover = hover;
        _pressed = pressed;
        UpdateFeedback();
    }

    internal void StartPreviewFill()
    {
        var previous = _frame.Meters.ToArray();
        previous[0] = previous[0] with { Remaining = 0 };
        AnimateQuotaChange(previous);
    }

    internal void CheckPreviewMotion(bool paused)
    {
        if (paused && (_hover || _pressed || _hoverTint != null || _mist.Opacity != 0 ||
            _cardContent.Opacity != 1 || _name.TextColor != AppPalette.Get("TextPrimary")))
            throw new InvalidOperationException("Pausing left pointer feedback on a card.");
        if (_frame.Running || _frame.Previous != null || this.AnimationIsRunning(Fill) ||
            this.AnimationIsRunning(MistAnimation) || _surface.AnimationIsRunning(SelectionFade) ||
            _refreshPaint?.HasPreviewMotion == true)
            throw new InvalidOperationException("A paused or reduced-motion card is still animating.");
    }
#endif

    private void StopHover()
    {
        this.AbortAnimation(MistAnimation);
        _hoverTint = null;
        _mist.Opacity = 0;
    }

    private void UpdateHoverBackground()
    {
        if (_motionPaused || _refreshPhase != RefreshPhase.Idle || _refreshMessage != null ||
            (!_hover && !_pressed))
        {
            if (_hoverTint != null) StopHover();
            return;
        }
        int limiting = LimitingMeter();
        var tint = limiting < 0 ? AppPalette.Get("Accent") : _frame.Meters[limiting].Ink;
        float remaining = limiting < 0 ? 1 : _frame.Meters[limiting].Remaining;
        bool animate = IsLoaded && CardMotion.Enabled && !_pressed;
        if (_hoverTint == tint && _hoverRemaining == remaining && _hoverAnimating == animate &&
            _hoverLight == AppPalette.IsLight) return;
        this.AbortAnimation(MistAnimation);
        _hoverTint = tint;
        _hoverRemaining = remaining;
        _hoverAnimating = animate;
        _hoverLight = AppPalette.IsLight;
        _mist.Opacity = 1;
        DrawTexture(_mist, ref _texture, HoverMist.Render(tint, remaining, _phase));
        if (!animate) return;
        float start = _phase % MathF.Tau;
        new Animation(t =>
        {
            _phase = start + (float)t * MathF.Tau;
            DrawTexture(_mist, ref _texture, HoverMist.Render(tint, remaining, _phase));
        }).Commit(this, MistAnimation, 32, CardMotion.MistMs,
            repeat: () => IsLoaded && _hover && CardMotion.Enabled);
    }

    private void ShowCardInfo(bool visible, bool animate)
    {
        void Set(VisualElement element) => SetRefreshVisibility(element, visible, animate);
        Set(_name);
        Set(_statusText);
        if (_apiFooter != null) Set(_apiFooter);
        foreach (var row in _quotaRows) Set(row);
        if (_resetAction != null)
        {
            _resetAction.IsVisible = visible && _dueRows != 0;
            Set(_resetAction);
        }
    }

    private void PaintRefresh()
    {
        if (_motionPaused || !IsLoaded || _refreshPhase == RefreshPhase.Idle) return;
        if (_hoverTint != null) StopHover();
        _refreshPaint ??= new RefreshPaint(_refreshLayer, ShowCardInfo);
        var (outer, inner) = RefreshColors();
        _refreshPaint.Start(_refreshPhase == RefreshPhase.Running, outer, inner);
    }

    private void ShowWindowsRefresh(bool completed, bool failed, int version)
    {
        if (_refreshPhase != RefreshPhase.Idle) PaintRefresh();
        else if (completed)
        {
            if (_refreshPaint == null) Finish();
            else _refreshPaint.Complete(failed, Finish);
        }
        else
        {
            _refreshPaint?.Stop();
            UpdateHoverBackground();
        }
        UpdateGaugeMotion();
        InvalidateGauge();

        void Finish()
        {
            if (version != _refreshFeedbackVersion) return;
            _refreshMessage = null;
            UpdateDescription();
            UpdateHoverBackground();
        }
    }

    private void UpdateRefillMarks(DateTimeOffset now)
    {
        var changed = false;
        for (int i = 0; i < _frame.Meters.Length; i++)
        {
            var marker = _error || _account?.RequiresSubscription != false ? default :
                RefillMark.For(_quotas[i], now);
            if (_frame.Marks[i] == marker) continue;
            _frame.Marks[i] = marker;
            changed = true;
        }
        if (changed) InvalidateGauge();
        UpdateGaugeMotion();
    }

    private bool _motionPaused;

    private void PauseEffects()
    {
        _refreshPaint?.Stop();
        if (_refreshPhase == RefreshPhase.Idle && _refreshMessage != null)
        {
            _refreshMessage = null;
            UpdateDescription();
        }
        StopHover();
        if (_hover || _pressed)
        {
            _hover = _pressed = false;
            UpdateCardHighlight();
        }
        this.AbortAnimation(Fill);
        _frame.Previous = null;
        StopSelectionFade();
    }

    internal void SetMotionPaused(bool paused)
    {
        if (_motionPaused == paused) return;
        _motionPaused = paused;
        if (paused) PauseEffects();
        else PaintRefresh();
        UpdateGaugeMotion();
        if (!paused) InvalidateGauge();
    }

    private void UpdateGaugeMotion()
    {
        bool motion = !_motionPaused && _gauge.IsLoaded && _gauge.IsVisible && CardMotion.Enabled;
        _frame.Running = motion && _refreshPhase == RefreshPhase.Running;
        bool animate = _frame.Running;
        // Idle tracks sleep until their next burst. Dashes and refresh keep their cadence.
        _frameInterval = _frame.Running ? 25 : int.MaxValue;
        for (int i = 0; motion && i < _frame.Meters.Length; i++)
        {
            var mark = _frame.Marks[i];
            if (!mark.HasGlow) continue;
            animate = true;
            if (mark.Drift) _frameInterval = Math.Min(_frameInterval, 60);
        }
        if (!animate)
        {
            Clock?.Remove(this);
            _frame.StopMotion();
            return;
        }
        Clock?.Register(this);
    }

    private void ResetWindowsEffects()
    {
        PauseEffects();
        _frame.StopMotion();
        Clock?.Remove(this);
        _selectionBackground = _surface.Background = null;
        if (_trackLights != null)
            foreach (var light in _trackLights) light.IsVisible = false;
    }
}
