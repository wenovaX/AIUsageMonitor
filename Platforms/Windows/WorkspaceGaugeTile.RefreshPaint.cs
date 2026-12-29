using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Storyboard = Microsoft.UI.Xaml.Media.Animation.Storyboard;
using NativeImage = Microsoft.UI.Xaml.Controls.Image;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    // Match Core Animation's timing functions. Solve the time coordinate before
    // evaluating the height so the check overshoots once and settles at 1.
    private static readonly Easing RevealCurve = TimingCurve(.42, 0, .58, 1);
    private static readonly Easing CheckCurve = TimingCurve(.2, 1.65, .4, 1);

    private static Easing TimingCurve(double x1, double y1, double x2, double y2) => new(time =>
    {
        double t = time;
        for (int i = 0; i < 5; i++)
        {
            double u = 1 - t;
            double x = (3 * u * u * x1 + 3 * u * t * x2 + t * t) * t;
            double slope = 3 * (u * u * x1 + 2 * u * t * (x2 - x1) + t * t * (1 - x2));
            t -= (x - time) / slope;
        }
        return (3 * (1 - t) * (1 - t) * y1 + 3 * (1 - t) * t * y2 + t * t) * t;
    });

    internal static void SetRefreshVisibility(VisualElement element, bool visible, bool animate)
    {
        const string reveal = "quota.reveal";
        element.AbortAnimation(reveal);
        if (visible && animate && element.Opacity < 1 && element.IsVisible && element.IsLoaded && CardMotion.Enabled)
            new Animation(t => element.Opacity = t, element.Opacity, 1).Commit(element, reveal,
                16, (uint)(1000 * CardMotion.Reveal), RevealCurve);
        else element.Opacity = visible ? 1 : 0;
    }

    private static void DrawTexture(Image host, ref WriteableBitmap? texture, byte[] pixels)
    {
        if (host.Handler?.PlatformView is not NativeImage image) return;
        texture ??= new WriteableBitmap(HoverMist.Width, HoverMist.Height);
        if (image.Source != texture)
        {
            image.Source = texture;
            image.Stretch = Microsoft.UI.Xaml.Media.Stretch.Fill;
        }
        pixels.CopyTo(texture.PixelBuffer);
        texture.Invalidate();
    }

    // Cards and the open drawer retain independent paint, even after a tile is recycled.
    // Only the initial spread updates pixels. All looping motion runs on the compositor.
    internal sealed class RefreshPaint
    {
        private const string Spread = "quota.spread";
        private readonly Grid _host;
        private readonly Action<bool, bool> _showInfo;
        private readonly Image _wash = new() { Aspect = Aspect.Fill, InputTransparent = true, Opacity = 0 };
        private readonly Label _status = CreateLabel(14, true);
        private WriteableBitmap? _texture;
        private Storyboard? _waitingMist;
        private MistWisp[]? _wisps;
        private BoxView[]? _dots;
        private Color _outer = Colors.Transparent;
        private Color? _inner;
        private RefreshPhase _phase;
        private int _generation;
        private bool _active, _light, _motion;

        internal RefreshPaint(Grid host, Action<bool, bool> showInfo)
        {
            _host = host;
            _showInfo = showInfo;
            _host.InputTransparent = true;
            _status.Opacity = 0;
            _status.ZIndex = 1;
            _host.Add(_wash);
            _host.Add(_status);
            _wash.Loaded += (_, _) => { if (_phase != RefreshPhase.Idle) Paint(false); };
            _wash.Unloaded += (_, _) =>
            {
                Stop();
                _texture = null;
                _waitingMist = null;
            };
        }

        internal bool Start(bool running, Color outer, Color? inner)
        {
            var phase = running ? RefreshPhase.Running : RefreshPhase.Queued;
            var wasQueued = _phase == RefreshPhase.Queued;
            _status.Text = LocalizationManager.Text(running ? "workspace.card_refreshing" : "workspace.card_queued");
            if (_phase == phase && _outer == outer && _inner == inner &&
                _light == AppPalette.IsLight && _motion == CardMotion.Enabled) return false;
            ResetAnimations();
            _phase = phase;
            _active = true;
            _light = AppPalette.IsLight;
            _motion = CardMotion.Enabled;
            _outer = outer;
            _inner = inner;
            _showInfo(false, false);
            _status.Opacity = 1;
            _status.FontSize = running ? 14 : 12;
            _status.TextColor = AppPalette.Get(running ? "TextPrimary" : "TextSecondary");
            if (_wash.IsLoaded) Paint(wasQueued);
            return true;
        }

        private void Paint(bool wasQueued)
        {
            bool running = _phase == RefreshPhase.Running;
            _wash.Opacity = running ? 1 : .72;
            var outer = running ? _outer : AppPalette.Get("TextMuted");
            var inner = running ? _inner : null;
            var neutral = running && wasQueued ? AppPalette.Get("TextMuted") : null;
            int previous = -1;
            void SpreadInk(double t)
            {
                int step = (int)Math.Round(t * InkMask.StepCount);
                if (step == previous) return;
                previous = step;
                DrawTexture(_wash, ref _texture, InkMask.Render(t, outer, inner, neutral));
            }
            if (_motion && running)
                new Animation(SpreadInk).Commit(_host, Spread, 32, CardMotion.SpreadMs, Easing.SinOut);
            else SpreadInk(1);
            StartFlow();
        }

        private void StartFlow()
        {
            if (!_motion || !_wash.IsLoaded) return;
            if (_phase == RefreshPhase.Queued)
            {
                if (_dots == null)
                {
                    _dots = new BoxView[3];
                    for (int i = 0; i < 3; i++)
                    {
                        var dot = _dots[i] = new BoxView
                        {
                            InputTransparent = true, WidthRequest = 3.5, HeightRequest = 3.5, CornerRadius = 2,
                            HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
                            TranslationX = (i - 1) * 9, TranslationY = 14, Opacity = 0
                        };
                        dot.Loaded += (_, _) => PlayQueued();
                        dot.Unloaded += (_, _) => { _waitingMist?.Stop(); _waitingMist = null; };
                        _host.Add(dot);
                    }
                }
                foreach (var dot in _dots) dot.Color = AppPalette.Get("Accent");
                PlayQueued();
            }
            else if (_phase == RefreshPhase.Running)
            {
                if (_wisps == null)
                {
                    _wisps = [new(0), new(1)];
                    foreach (var wisp in _wisps) _host.Add(wisp);
                }
                _wisps[0].Start(_outer);
                _wisps[1].Start(_inner ?? AppPalette.Get("Accent"));
            }
        }
        private void PlayQueued()
        {
            if (!_motion || _phase != RefreshPhase.Queued || _wash.Handler?.PlatformView is not NativeImage image ||
                _dots == null || _dots.Any(d => d?.IsLoaded != true)) return;
            const double stagger = .23;
            double lead = (_dots.Length - 1) * stagger;
            if (_waitingMist == null)
            {
                _waitingMist = new Storyboard();
                // InkMask bakes the neutral wash alpha (.22) into its pixels.
                Animate(_waitingMist, image, "Opacity", RefreshMist.Wait / 2,
                    .14 * .72 / .22, .30 * .72 / .22, reverse: true, delay: lead);
                for (int i = 0; i < _dots.Length; i++)
                    Animate(_waitingMist, (Microsoft.UI.Xaml.DependencyObject)_dots[i].Handler!.PlatformView!,
                        "Opacity", CardMotion.QueuePulse, .24, .95, reverse: true, delay: i * stagger, pulse: true);
            }
            _waitingMist.Begin();
            // Start with all three dots on screen, at the same phase offsets as Catalyst.
            _waitingMist.SeekAlignedToLastTick(TimeSpan.FromSeconds(lead));
        }

        private void StopFlow()
        {
            _waitingMist?.Stop();
            if (_wisps != null)
                foreach (var wisp in _wisps) wisp.Stop();
        }

        private void ResetAnimations()
        {
            _generation++;
            _host.AbortAnimation(Spread);
            StopFlow();
            ReduceMotion();
        }

        internal void ReduceMotion()
        {
            _status.CancelAnimations();
            _wash.CancelAnimations();
            _status.Scale = 1;
        }

        internal void Complete(bool failed, Action? finished = null)
        {
            if (!_active)
            {
                finished?.Invoke();
                return;
            }
            ResetAnimations();
            _phase = RefreshPhase.Idle;
            _status.FontSize = failed ? 13 : 22;
            _status.TextColor = AppPalette.Get(failed ? "Danger" : "Success");
            _status.Text = failed ? LocalizationManager.Text("workspace.refresh_failed") : "✓";
            _status.Opacity = 1;
            if (CardMotion.Enabled && !failed)
            {
                _status.Scale = .56;
                _ = _status.ScaleToAsync(1, (uint)(CardMotion.Check * 1000), CheckCurve);
            }
            int generation = _generation;
            _host.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(failed ? CardMotion.FailedMs : CardMotion.CompletedMs), async () =>
            {
                if (generation != _generation) return;
                _showInfo(true, true);
                if (CardMotion.Enabled)
                {
                    _ = _status.FadeToAsync(0, (uint)(CardMotion.LabelFade * 1000));
                    await _wash.FadeToAsync(0, (uint)(CardMotion.Reveal * 1000));
                }
                if (generation != _generation) return;
                Stop();
                finished?.Invoke();
            });
        }

        internal void Stop()
        {
            if (!_active) return;
            ResetAnimations();
            _phase = RefreshPhase.Idle;
            _active = false;
            _status.Opacity = _wash.Opacity = 0;
            _showInfo(true, false);
        }

#if DOCUMENTATION_PREVIEW
        internal bool WispsLoaded => _wisps != null && _wisps.All(w => w.IsLoaded);
        internal bool HasPreviewMotion => _host.AnimationIsRunning(Spread) || _status.Scale != 1 ||
            _waitingMist?.GetCurrentState() == Microsoft.UI.Xaml.Media.Animation.ClockState.Active ||
            _wisps?.Any(wisp => wisp.IsPlaying) == true;

        internal void SetPreviewFlow(bool active)
        {
            StopFlow();
            if (active) StartFlow();
        }
#endif
    }
}
