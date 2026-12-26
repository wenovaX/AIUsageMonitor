using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using NativeImage = Microsoft.UI.Xaml.Controls.Image;
using Translate = Microsoft.UI.Xaml.Media.TranslateTransform;
using AIUsageMonitor.Services;
using Storyboard = Microsoft.UI.Xaml.Media.Animation.Storyboard;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    private Storyboard? _waitingMist;
    private MistWisp[]? _wisps;

    // Only a running card needs the two extra images. Retain them for the
    // lifetime of the recycled tile, never for the lifetime of the account.
    private sealed class MistWisp : Image
    {
        private readonly int _layer;
        private WriteableBitmap? _bitmap;
        private Storyboard? _story;
        private Color? _ink;
        private bool _active, _dirty, _light;
        private static readonly byte[] Pixels = new byte[RefreshMist.Width * RefreshMist.Height * 4];

        internal MistWisp(int layer)
        {
            _layer = layer;
            Aspect = Aspect.Fill;
            InputTransparent = true;
            Opacity = 0;
            Loaded += (_, _) => { if (_active) Play(); };
            Unloaded += (_, _) =>
            {
                Stop();
                _story = null;
                _bitmap = null;
            };
        }

        internal void Start(Color ink)
        {
            if (_light != AppPalette.IsLight)
            {
                _light = AppPalette.IsLight;
                _story = null;
            }
            _dirty |= _ink != ink;
            _ink = ink;
            _active = true;
            if (IsLoaded) Play();
        }

        private void Play()
        {
            if (Handler?.PlatformView is not NativeImage image || _ink == null) return;
            if (_bitmap == null || _dirty)
            {
                _bitmap ??= new WriteableBitmap(RefreshMist.Width, RefreshMist.Height);
                var mask = RefreshMist.Masks[_layer];
                for (int i = 0; i < mask.Length; i++)
                    WritePixel(Pixels, 4 * i, _ink, mask[i] / 255f);
                Pixels.CopyTo(_bitmap.PixelBuffer);
                _bitmap.Invalidate();
                _dirty = false;
            }
            image.Source = _bitmap;
            image.Stretch = Microsoft.UI.Xaml.Media.Stretch.Fill;
            if (_story == null)
            {
                var transform = new Translate();
                image.RenderTransform = transform;
                double x = RefreshMist.TravelX * CardMetrics.Width * (_layer == 0 ? 1 : -1);
                double y = RefreshMist.TravelY * CardMetrics.Height * (_layer == 0 ? 1 : -1);
                double seconds = RefreshMist.Cycle(_layer);
                _story = new Storyboard();
                Animate(_story, transform, "X", seconds, x, -x);
                Animate(_story, transform, "Y", seconds, y, -y);
                var opacity = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
                void Key(double t, double value) => opacity.KeyFrames.Add(new LinearDoubleKeyFrame
                {
                    KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds * t)), Value = value
                });
                double peak = RefreshMist.Peak(_layer);
                Key(0, 0);
                Key(_layer == 0 ? .22 : .43, peak);
                Key(.70, peak * .68);
                Key(1, 0);
                Storyboard.SetTarget(opacity, image);
                Storyboard.SetTargetProperty(opacity, "Opacity");
                _story.Children.Add(opacity);
            }
            _story.Begin();
        }

        internal void Stop()
        {
            _active = false;
            _story?.Stop();
        }
    }

    private static void Animate(Storyboard story, Microsoft.UI.Xaml.DependencyObject target,
        string property, double duration, double from, double to, bool reverse = false)
    {
        var motion = new DoubleAnimation
        {
            From = from, To = to, Duration = TimeSpan.FromSeconds(duration),
            AutoReverse = reverse, RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(motion, target);
        Storyboard.SetTargetProperty(motion, property);
        story.Children.Add(motion);
    }

#if DOCUMENTATION_PREVIEW
    internal void SetPreviewFlow(bool active)
    {
        StopMistFlow();
        if (!active || _refreshPhase == RefreshPhase.Idle) return;
        var meters = _frame.Meters;
        StartMistFlow(_refreshPhase == RefreshPhase.Running,
            meters.Length > 0 ? meters[^1].Ink : AppPalette.Get("Accent"), meters.Length == 2 ? meters[0].Ink : null);
    }

    internal async Task CheckMistAsync()
    {
        var root = (Microsoft.UI.Xaml.FrameworkElement)Handler!.PlatformView!;
        var bounds = Bounds;
        if (!CardMotion.Enabled) return;
        if (_wisps == null || _wisps.Any(w => !w.IsLoaded))
            throw new InvalidOperationException("Refresh mist did not load.");
        for (int i = 0; i < 8; i++)
        {
            await Task.Delay(270);
            if (bounds != Bounds) throw new InvalidOperationException("Mist moved its card.");
            await DocumentationPreview.CaptureAsync(root, $"Mist-{i}");
        }
    }
#endif

    private void StopMistFlow()
    {
        _waitingMist?.Stop();
        if (_wisps != null)
            foreach (var wisp in _wisps) wisp.Stop();
    }

    private void StartMistFlow(bool running, Color outer, Color? inner)
    {
        if (!_mist.IsLoaded || _motionPaused || !CardMotion.Enabled) return;
        if (!running)
        {
            if (_mist.Handler?.PlatformView is not NativeImage image) return;
            if (_waitingMist == null)
            {
                _waitingMist = new Storyboard();
                Animate(_waitingMist, image, "Opacity", RefreshMist.Wait / 2, .45, 1, reverse: true);
            }
            _waitingMist.Begin();
            return;
        }
        if (_wisps == null)
        {
            _wisps = [new(0), new(1)];
            var veil = new Grid { IsClippedToBounds = true, InputTransparent = true };
            foreach (var wisp in _wisps) veil.Children.Add(wisp);
            Children.Insert(Children.IndexOf(_cardContent), veil);
        }
        _wisps[0].Start(outer);
        _wisps[1].Start(inner ?? AppPalette.Get("Accent"));
    }
}
