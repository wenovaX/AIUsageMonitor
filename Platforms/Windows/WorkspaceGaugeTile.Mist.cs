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
    // Only a running card needs the two extra images. Retain them for the
    // lifetime of the recycled tile, never for the lifetime of the account.
    private sealed class MistWisp : Image
    {
        private readonly int _layer;
        private WriteableBitmap? _bitmap;
        private Storyboard? _story;
        private Color? _ink;
        private bool _active, _dirty, _light;
#if DOCUMENTATION_PREVIEW
        internal bool IsPlaying => _active || _story?.GetCurrentState() == ClockState.Active;
#endif
        private static readonly byte[] Pixels = new byte[RefreshMist.Width * RefreshMist.Height * 4];

        internal MistWisp(int layer)
        {
            _layer = layer;
            Aspect = Aspect.Fill;
            InputTransparent = true;
            Opacity = 0;
            Loaded += (_, _) => { if (_active) Play(); };
            SizeChanged += (_, _) =>
            {
                _story?.Stop();
                _story = null;
                if (_active && IsLoaded) Play();
            };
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
            if (Width <= 0 || Height <= 0 || Handler?.PlatformView is not NativeImage image || _ink == null) return;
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
                double x = RefreshMist.TravelX * Width * (_layer == 0 ? 1 : -1);
                double y = RefreshMist.TravelY * Height * (_layer == 0 ? 1 : -1);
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
        string property, double duration, double from, double to, bool reverse = false, double delay = 0, bool pulse = false)
    {
        // The two mist layers travel linearly. Only the queue dots ease at each end.
        Timeline motion;
        if (pulse)
        {
            var dots = new DoubleAnimationUsingKeyFrames();
            dots.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = from });
            dots.KeyFrames.Add(new SplineDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(duration)),
                Value = to,
                KeySpline = new KeySpline { ControlPoint1 = new(.42, 0), ControlPoint2 = new(.58, 1) }
            });
            motion = dots;
        }
        else motion = new DoubleAnimation
        {
            From = from, To = to, Duration = TimeSpan.FromSeconds(duration)
        };
        motion.BeginTime = TimeSpan.FromSeconds(delay);
        motion.AutoReverse = reverse;
        motion.RepeatBehavior = RepeatBehavior.Forever;
        Storyboard.SetTarget(motion, target);
        Storyboard.SetTargetProperty(motion, property);
        story.Children.Add(motion);
    }

#if DOCUMENTATION_PREVIEW
    internal void SetPreviewFlow(bool active) => _refreshPaint?.SetPreviewFlow(active);

    internal async Task CheckMistAsync()
    {
        var root = (Microsoft.UI.Xaml.FrameworkElement)Handler!.PlatformView!;
        var bounds = Bounds;
        if (!CardMotion.Enabled) return;
        if (_refreshPaint?.WispsLoaded != true)
            throw new InvalidOperationException("Refresh mist did not load.");
        for (int i = 0; i < 8; i++)
        {
            await Task.Delay(270);
            if (bounds != Bounds) throw new InvalidOperationException("Mist moved its card.");
            await DocumentationPreview.CaptureAsync(root, $"Mist-{i}");
        }
    }
#endif
}
