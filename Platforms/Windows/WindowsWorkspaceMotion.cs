using System.Numerics;
using System.Runtime.CompilerServices;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using UIElement = Microsoft.UI.Xaml.UIElement;

namespace AIUsageMonitor.Views;

// WinUI copies an animation when it starts. Reuse the curves on the UI thread
// without retaining the account, popup or native view that played them.
internal sealed class WindowsWorkspaceMotion : IWorkspaceMotion
{
#if DOCUMENTATION_PREVIEW
    internal static bool Played { get; private set; }
    internal static bool Failed { get; private set; }
    internal static int Reversals { get; private set; }
#endif
    private readonly ConditionalWeakTable<UIElement, TaskCompletionSource> _closing = new();
    private Compositor? _compositor;
    private ScalarKeyFrameAnimation _fade = null!;
    private Vector3KeyFrameAnimation _move = null!;
    private CubicBezierEasingFunction _ease = null!;

    public void Reveal(VisualElement element, double seconds, int x, int y, float opacity) =>
        Play(element, seconds, new Vector3(x, y, 0), opacity, closing: false);

    public Task HideAsync(VisualElement element, int y) =>
        Play(element, CardMotion.Hide, new Vector3(0, y, 0), 0, closing: true);

    private Task Play(VisualElement element, double seconds, Vector3 offset, float opacity, bool closing)
    {
        if (element.Handler?.PlatformView is not UIElement target) return Task.CompletedTask;

        try
        {
            // Always release the old awaiter; the view's transition token protects a reopen.
            bool reversing = _closing.TryGetValue(target, out var pending) && pending.TrySetResult();
            _closing.Remove(target);
            ElementCompositionPreview.SetIsTranslationEnabled(target, true);
            var visual = ElementCompositionPreview.GetElementVisual(target);
            bool animate = CardMotion.Enabled;
            if (!animate || (!closing && !reversing))
            {
                visual.StopAnimation("Opacity");
                visual.StopAnimation("Translation");
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                visual.Opacity = 1;
                if (!animate) return Task.CompletedTask;
            }

            var compositor = visual.Compositor;
            if (_compositor != compositor)
            {
                _fade = compositor.CreateScalarKeyFrameAnimation();
                _move = compositor.CreateVector3KeyFrameAnimation();
                _ease = compositor.CreateCubicBezierEasingFunction(Vector2.Zero, new Vector2(.58f, 1));
                _compositor = compositor;
            }

            _fade.Duration = _move.Duration = TimeSpan.FromSeconds(seconds);
            if (closing || reversing)
            {
                // Replace the animation in place instead of snapping back to full opacity.
                _fade.InsertExpressionKeyFrame(0, "this.StartingValue");
                _move.InsertExpressionKeyFrame(0, "this.StartingValue");
#if DOCUMENTATION_PREVIEW
                if (reversing) Reversals++;
#endif
            }
            else
            {
                _fade.InsertKeyFrame(0, opacity);
                _move.InsertKeyFrame(0, offset);
            }
            _fade.InsertKeyFrame(1, closing ? 0 : 1, _ease);
            _move.InsertKeyFrame(1, closing ? offset : Vector3.Zero, _ease);

            var batch = closing ? compositor.CreateScopedBatch(CompositionBatchTypes.Animation) : null;
            try
            {
                visual.StartAnimation("Opacity", _fade);
                visual.StartAnimation("Translation", _move);
#if DOCUMENTATION_PREVIEW
                Played = true;
#endif
                if (batch == null) return Task.CompletedTask;

                var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _closing.Add(target, completion);
                batch.Completed += (_, _) => completion.TrySetResult();
                return completion.Task;
            }
            finally { batch?.End(); }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The window can be detached between the pointer event and the animation.
#if DOCUMENTATION_PREVIEW
            Failed = true;
#endif
            Log.Error("Workspace transition unavailable", ex);
            return Task.CompletedTask;
        }
    }
}
