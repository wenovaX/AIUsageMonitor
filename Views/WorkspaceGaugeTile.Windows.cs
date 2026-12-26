#if WINDOWS
using AIUsageMonitor.Services;
using AIUsageMonitor.Localization;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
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
    private bool _showingResult;
    private readonly Label _refreshIcon = CreateLabel(16, true);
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
        _refreshIcon.InputTransparent = true;
        _refreshIcon.IsVisible = false;
        _mist.Loaded += (_, _) =>
        {
            if (_refreshPhase != RefreshPhase.Idle) PaintRefresh();
        };
        _gauge.Loaded += (_, _) => UpdateGaugeMotion();
        _gauge.Unloaded += (_, _) => Clock?.Remove(this);
        Children.Add(_surface);
        Children.Add(_mist);
        _mist.Opacity = 0;
        _service.HorizontalOptions = LayoutOptions.Start;
        _service.VerticalOptions = LayoutOptions.Start;
        _service.Margin = new Thickness(4, 1, 0, 0);
        _service.MaximumWidthRequest = 94;
        _cardContent.Children.Add(_service);
        Unloaded += (_, _) =>
        {
            _hover = _pressed = false;
            this.AbortAnimation(MistAnimation);
            _mist.Opacity = 0;
            StopMistFlow();
            _waitingMist = null;
            _texture = null;
        };
    }

    internal void SetGrouping(bool grouped)
    {
        if (_grouped == grouped) return;
        _grouped = grouped;
        if (_provider is { } provider) UpdateWindowsIdentity(provider);
    }

    private void UpdateWindowsIdentity(AiProvider provider)
    {
        var identity = WorkspaceProviderIdentity.For(provider);
        _service.Text = $"{identity.Mark}  {provider.Label()}";
        _service.TextColor = identity.ShortArc;
        var api = _account?.ApiMetrics;
        UpdateApiFooter(api, identity.ShortArc);
        _service.IsVisible = !_grouped || api != null || !_planTag.IsVisible;
        _planLine.Margin = new Thickness(4, _service.IsVisible ? 16 : 4, 0, 0);
        SizePlanTag();
        _service.FontSize = api == null ? 11 : 12;
        _service.Margin = api == null ? new Thickness(4, 1, 0, 0) : new Thickness(9, 7, 11, 0);
        _service.MaximumWidthRequest = api == null ? 94 : 186;
        _name.Margin = _statusText.Margin = api == null ? new Thickness(4, 0, 40, 0) : new Thickness(9, 0, 11, 0);
        _frame.RefillInk = AppPalette.Get("GaugeRefill");
        _frame.DigitBackground = AppPalette.Get("Canvas");
        UpdateSelectionBackground();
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

    private void UpdateSelectionBackground()
    {
        _selectionBackground = null;
        if (_account is not { } account) return;
        var tint = WorkspaceProviderIdentity.For(account.Provider).DrawerTint;
        if (_selected)
        {
            _selectionBackground = new LinearGradientBrush(new GradientStopCollection
            {
                new(tint, 0), new(AppPalette.Get("Surface"), .65f),
                new(AppPalette.Get("WorkspaceSelection"), 1)
            }, new Point(0, 0), new Point(1, 1));
        }
        _surface.Background = _selectionBackground ?? (account.ApiMetrics != null
            ? new SolidColorBrush(tint.WithAlpha(.55f)) : null);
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

    internal void SetPreviewHover(bool hover)
    {
        _hover = hover;
        UpdateFeedback();
    }
#endif

    private void DrawTexture(byte[] pixels)
    {
        if (_mist.Handler?.PlatformView is not Microsoft.UI.Xaml.Controls.Image image) return;
        if (_texture == null)
        {
            _texture = new WriteableBitmap(HoverMist.Width, HoverMist.Height);
            image.Source = _texture;
            image.Stretch = Microsoft.UI.Xaml.Media.Stretch.Fill;
        }
        pixels.CopyTo(_texture.PixelBuffer);
        _texture.Invalidate();
    }

    private void UpdateHoverBackground()
    {
        if (_refreshPhase != RefreshPhase.Idle || _showingResult) return;
        this.AbortAnimation(MistAnimation);
        if (!_hover && !_pressed)
        {
            _mist.Opacity = 0;
            return;
        }
        var tint = AppPalette.Get("Accent");
        float remaining = 2;
        for (int i = 0; i < _frame.Meters.Length; i++)
        {
            var meter = _frame.Meters[i];
            if (_error || _quotas[i].Limit <= 0 || meter.Remaining >= remaining) continue;
            remaining = meter.Remaining;
            tint = meter.Ink;
        }
        remaining = Math.Min(1, remaining);
        _mist.Opacity = 1;
        DrawTexture(HoverMist.Render(tint, remaining, _phase));
        if (!IsLoaded || !CardMotion.Enabled || _pressed) return;
        float start = _phase;
        new Animation(t =>
        {
            _phase = start + (float)t * MathF.Tau;
            DrawTexture(HoverMist.Render(tint, remaining, _phase));
        }).Commit(this, MistAnimation, 32, CardMotion.MistMs,
            repeat: () => IsLoaded && _hover && CardMotion.Enabled);
    }

    private void PaintRefresh()
    {
        StopMistFlow();
        this.AbortAnimation(MistAnimation);
        bool running = _refreshPhase == RefreshPhase.Running;
        var meters = _frame.Meters;
        var outer = !running ? AppPalette.Get("TextMuted") :
            meters.Length == 0 ? AppPalette.Get("Accent") : meters[^1].Ink;
        var inner = running && meters.Length == 2 ? meters[0].Ink : null;
        _mist.Opacity = running ? 1 : .72;
        var neutral = _frame.Queued && running ? AppPalette.Get("TextMuted") : null;
        StartMistFlow(running, outer, inner);
        void Paint(double t) => DrawTexture(InkMask.Render(t, outer, inner, neutral));
        if (!running || !CardMotion.Enabled || _motionPaused) Paint(1);
        else new Animation(Paint).Commit(this, MistAnimation, 32, CardMotion.SpreadMs, Easing.SinOut);
    }

    private void ShowWindowsRefresh(bool completed, bool failed, int version)
    {
        this.AbortAnimation(MistAnimation);
        _refreshIcon.CancelAnimations();
        _mist.CancelAnimations();
        _showingResult = completed;
        bool active = _refreshPhase != RefreshPhase.Idle;
        if (!active) StopMistFlow();
        bool show = active || completed;
        _refreshIcon.IsVisible = show;
        _refreshIcon.Scale = 1;
        _refreshIcon.Opacity = 1;
        _name.Opacity = _statusText.Opacity = show ? 0 : 1;
        if (_apiFooter != null) _apiFooter.Opacity = _name.Opacity;
        foreach (var row in _quotaRows) row.Opacity = show ? 0 : 1;
        if (_resetAction != null) _resetAction.IsVisible = !show && _dueRows != 0;
        if (active)
        {
            _refreshIcon.FontSize = 14;
            _refreshIcon.TextColor = AppPalette.Get("TextPrimary");
            _refreshIcon.Text = LocalizationManager.Text(_refreshPhase == RefreshPhase.Running
                ? "workspace.card_refreshing" : "workspace.card_queued");
            PaintRefresh();
        }
        else if (completed)
        {
            _refreshIcon.FontSize = failed ? 15 : 26;
            _refreshIcon.TextColor = AppPalette.Get(failed ? "Danger" : "Success");
            _refreshIcon.Text = failed ? LocalizationManager.Text("workspace.refresh_failed") : "✓";
            if (CardMotion.Enabled && !failed)
            {
                _refreshIcon.Scale = .56;
                _ = _refreshIcon.ScaleToAsync(1, (uint)(CardMotion.Check * 1000), Easing.SpringOut);
            }
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(failed ? CardMotion.FailedMs : CardMotion.CompletedMs), async () =>
            {
                if (version != _refreshFeedbackVersion) return;
                if (CardMotion.Enabled)
                {
                    _ = _refreshIcon.FadeToAsync(0, (uint)(CardMotion.LabelFade * 1000));
                    await _mist.FadeToAsync(0, (uint)(CardMotion.Reveal * 1000));
                }
                if (version == _refreshFeedbackVersion) ShowWindowsRefresh(false, false, version);
            });
        }
        else UpdateHoverBackground();
        UpdateGaugeMotion();
        InvalidateGauge();
    }

    private void UpdateRefillMarks(DateTimeOffset now)
    {
        var changed = false;
        for (int i = 0; i < _frame.Meters.Length; i++)
        {
            var quota = _quotas[i];
            var pulse = ProviderQuotaSummary.RefillPulseProgress(quota, now);
            var marker = _error || _account?.RequiresSubscription != false ? default :
                new RefillMark(ProviderQuotaSummary.RemainingRefillFraction(quota, now),
                    ProviderQuotaSummary.RefillStrength(quota), pulse,
                    quota.Used >= quota.Limit * .5 || pulse.HasValue,
                    ProviderQuotaSummary.RefillLabel(quota, now), RefillCue.For(quota.ResetsAt - now));
            if (_frame.Marks[i] == marker) continue;
            _frame.Marks[i] = marker;
            changed = true;
        }
        if (changed) InvalidateGauge();
        UpdateGaugeMotion();
    }

    private bool _motionPaused;

    internal void SetMotionPaused(bool paused)
    {
        if (_motionPaused == paused) return;
        _motionPaused = paused;
        if (paused)
        {
            StopMistFlow();
            _hover = _pressed = false;
            this.AbortAnimation(MistAnimation);
            if (_refreshPhase == RefreshPhase.Idle) _mist.Opacity = 0;
        }
        else if (_refreshPhase != RefreshPhase.Idle && IsLoaded) PaintRefresh();
        UpdateGaugeMotion();
        if (!paused) InvalidateGauge();
    }

    private void UpdateGaugeMotion()
    {
        bool motion = !_motionPaused && _gauge.IsLoaded && _gauge.IsVisible && CardMotion.Enabled;
        _frame.Queued = motion && _refreshPhase == RefreshPhase.Queued;
        _frame.Running = motion && _refreshPhase == RefreshPhase.Running;
        bool animate = _frame.Queued || _frame.Running;
        // Idle tracks sleep until their next burst. Dashes and refresh keep their cadence.
        _frameInterval = _frame.Running ? 25 : _frame.Queued ? 60 : int.MaxValue;
        for (int i = 0; motion && i < _frame.Meters.Length; i++)
        {
            var mark = _frame.Marks[i];
            if (!mark.Visible) continue;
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
        this.AbortAnimation(Fill);
        _frame.Previous = null;
        _hover = _pressed = false;
        ShowWindowsRefresh(false, false, _refreshFeedbackVersion);
        Clock?.Remove(this);
        _selectionBackground = _surface.Background = null;
    }
}
#endif
