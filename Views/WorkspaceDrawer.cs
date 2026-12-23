#if WINDOWS
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using AIUsageMonitor.Services;
#endif

namespace AIUsageMonitor.Views;

public sealed class WorkspaceDrawer : Border
{
#if WINDOWS
    private Storyboard? _slide;
    private Storyboard? _contentTransition;
    private TaskCompletionSource? _slideCompletion;
    public bool AnimationsEnabled => CardMotion.Enabled;
#elif MACCATALYST
    // Catalyst uses native transitions without the MAUI slide, snapshot or scroll animation.
    public bool AnimationsEnabled => false;
#else
    public bool AnimationsEnabled => true;
#endif

    private const string ContentTransitionName = "DrawerContentTransition";
    private const string StackTransitionName = "DrawerStackTransition";

    internal async Task<bool> CapturePreviousFaceAsync(Image previousFace, Func<bool> isCurrent)
    {
#if WINDOWS
        if (Handler?.PlatformView is Microsoft.UI.Xaml.FrameworkElement panel &&
            previousFace.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.Image image)
        {
            try
            {
                // Only the visible drawer is copied. Hold the bitmap in memory for one transition.
                var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
                await bitmap.RenderAsync(panel);
                if (!isCurrent() || bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0)
                    return false;

                previousFace.HeightRequest = Height;
                image.Source = bitmap;
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                Log.Error("Could not capture the previous workspace card", ex);
            }
        }
#else
        await Task.CompletedTask;
#endif
        return false;
    }

    internal void TransitionStack(VisualElement front, Image back, int direction)
    {
        const uint duration = 315;
        double travel = Math.Clamp(Width * 0.08, 34, 66) * direction;
        back.ZIndex = 1;
        void Draw(double progress)
        {
            if (progress >= 0.24 && back.ZIndex != 0)
                back.ZIndex = 0;

            double arrive = Easing.CubicOut.Ease(progress);
            double leave = Easing.SinOut.Ease(progress);
            front.TranslationX = travel * (1 - arrive);
            front.TranslationY = 15 * (1 - arrive);
            front.Scale = 0.90 + 0.10 * arrive;
            front.Opacity = Math.Min(1, 0.32 + progress * 1.35);
            back.TranslationX = -travel * leave;
            back.TranslationY = 14 * leave;
            back.Scale = 1 - 0.09 * leave;
            back.Opacity = Math.Clamp(1.15 - progress * 1.15, 0, 1);
        }

        Draw(0);
        new Animation(Draw).Commit(front, StackTransitionName, length: duration,
            finished: (_, canceled) =>
            {
                if (!canceled)
                    StopStackTransition(front, back);
            });
    }

    internal void StopStackTransition(VisualElement front, Image back)
    {
        front.AbortAnimation(StackTransitionName);
        front.TranslationX = front.TranslationY = 0;
        front.Scale = front.Opacity = 1;
        back.Opacity = 0;
        back.ZIndex = 0;
        back.TranslationX = back.TranslationY = 0;
        back.Scale = 1;
        back.HeightRequest = -1;
#if WINDOWS
        if (back.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.Image image)
            image.Source = null;
#endif
    }

    internal void TransitionContent(int direction, params VisualElement[] content)
    {
        StopContentTransition(content);
        if (!AnimationsEnabled)
            return;

        const uint duration = 330;
        double offset = direction * Math.Clamp(Width * 0.10, 42, 72);
        const double initialScale = 0.78;
        const double initialOpacity = 0.18;
#if WINDOWS
        if (content.All(view => view.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement))
        {
            var transition = new Storyboard();
            foreach (var view in content)
            {
                var element = (Microsoft.UI.Xaml.UIElement)view.Handler!.PlatformView!;
                var transform = new CompositeTransform { CenterX = Math.Max(0, view.Width / 2) };
                element.RenderTransform = transform;
                AddAnimation(transform, nameof(CompositeTransform.TranslateX), offset, 0);
                AddAnimation(transform, nameof(CompositeTransform.ScaleX), initialScale, 1);
                AddAnimation(element, nameof(Microsoft.UI.Xaml.UIElement.Opacity), initialOpacity, 1);
            }
            _contentTransition = transition;
            try
            {
                transition.Begin();
                return;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                Log.Error("Could not start the WinUI drawer content transition", ex);
                StopContentTransition(content);
                foreach (var view in content)
                {
                    var element = (Microsoft.UI.Xaml.UIElement)view.Handler!.PlatformView!;
                    element.ClearValue(Microsoft.UI.Xaml.UIElement.RenderTransformProperty);
                }
            }

            void AddAnimation(Microsoft.UI.Xaml.DependencyObject target, string property, double from, double to)
            {
                var animation = new DoubleAnimation
                {
                    From = from,
                    To = to,
                    Duration = TimeSpan.FromMilliseconds(duration),
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(animation, target);
                Storyboard.SetTargetProperty(animation, property);
                transition.Children.Add(animation);
            }
        }
#endif
        foreach (var view in content)
        {
            view.TranslationX = offset;
            view.ScaleX = initialScale;
            view.Opacity = initialOpacity;
            new Animation(progress =>
            {
                view.TranslationX = offset * (1 - progress);
                view.ScaleX = initialScale + (1 - initialScale) * progress;
                view.Opacity = initialOpacity + (1 - initialOpacity) * progress;
            }).Commit(view, ContentTransitionName, length: duration, easing: Easing.SinOut);
        }
    }

    internal void StopContentTransition(params VisualElement[] content)
    {
#if WINDOWS
        _contentTransition?.Stop();
        _contentTransition = null;
#endif
        foreach (var view in content)
        {
            view.AbortAnimation(ContentTransitionName);
            view.TranslationX = 0;
            view.ScaleX = 1;
            view.Opacity = 1;
        }
    }

    internal Task SlideToAsync(double target, uint duration, bool opening, double? initialOffset = null)
    {
#if MACCATALYST
        if (!opening) return MacWorkspaceMotion.HideAsync(this, 7);
        MacWorkspaceMotion.Reveal(this, CardMotion.DrawerOpen, 0, 12, .62f);
        return Task.CompletedTask;
#else
#if WINDOWS
        if (Handler?.PlatformView is Microsoft.UI.Xaml.UIElement element)
        {
            try
            {
                return StartWindowsSlide(element, target, duration, opening, initialOffset);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                Log.Error("Could not start the WinUI drawer animation", ex);
                StopWindowsSlide();
                element.ClearValue(Microsoft.UI.Xaml.UIElement.RenderTransformProperty);
            }
        }
#endif
        this.CancelAnimations();
        if (!AnimationsEnabled)
        {
            TranslationY = target;
            return Task.CompletedTask;
        }
        TranslationY = initialOffset ?? TranslationY;
        return this.TranslateToAsync(0, target, duration, opening ? Easing.CubicOut : Easing.CubicInOut);
#endif
    }

#if WINDOWS
    private Task StartWindowsSlide(Microsoft.UI.Xaml.UIElement element, double target, uint duration, bool opening, double? initialOffset)
    {
        if (element.RenderTransform is not TranslateTransform transform)
        {
            transform = new TranslateTransform { Y = TranslationY };
            element.RenderTransform = transform;
        }

        var start = initialOffset ?? transform.Y;
        StopWindowsSlide();
        transform.Y = start;
        if (!AnimationsEnabled || Math.Abs(start - target) < 0.5)
        {
            transform.Y = target;
            return Task.CompletedTask;
        }

        var slide = new Storyboard();
        var animation = new DoubleAnimation
        {
            From = start,
            To = target,
            Duration = TimeSpan.FromMilliseconds(duration),
            EasingFunction = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(animation, transform);
        Storyboard.SetTargetProperty(animation, nameof(TranslateTransform.Y));
        slide.Children.Add(animation);

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _slide = slide;
        _slideCompletion = completion;
        slide.Completed += (_, _) =>
        {
            if (_slide == slide)
            {
                transform.Y = target;
                StopWindowsSlide();
            }
        };
        slide.Begin();
        return completion.Task;
    }

    private void StopWindowsSlide()
    {
        var slide = _slide;
        _slide = null;
        slide?.Stop();
        _slideCompletion?.TrySetResult();
        _slideCompletion = null;
    }
#endif
}
