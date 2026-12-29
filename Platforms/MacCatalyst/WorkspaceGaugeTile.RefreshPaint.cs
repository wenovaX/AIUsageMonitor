using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using Microsoft.Maui.Platform;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    // Both surfaces use the same masks and timing, but own their layers and completion callbacks.
    internal sealed class RefreshPaint(VisualElement host, Action<bool, bool> showInfo)
    {
        // UIFontWeight resolves native symbols. Share these fixed-size fonts across cards.
        private static class RefreshFonts
        {
            internal static readonly UIFont Queued = UIFont.SystemFontOfSize(15, UIFontWeight.Semibold)!;
            internal static readonly UIFont Running = UIFont.SystemFontOfSize(16, UIFontWeight.Semibold)!;
            internal static readonly UIFont Check = UIFont.SystemFontOfSize(26, UIFontWeight.Bold)!;
        }

        private CALayer? _wash;
        private CALayer? _queuedMask;
        private CALayer? _flow;
        private CALayer? _queueDots;
        private UILabel? _refreshLabel;

        private int _generation;

        private void StopMistFlow()
        {
            _wash?.RemoveAnimation("quota.refill.opacity");
            _flow?.RemoveFromSuperLayer();
            _flow?.Dispose();
            _flow = null;
        }

        private void StartMistFlow(CALayer host, CGRect bounds, Color outer, Color inner)
        {
            var flow = _flow = new CALayer { Frame = bounds };
            host.InsertSublayerAbove(flow, _wash!);
            for (int i = 0; i < 2; ++i)
            {
                using var mask = new CALayer { Frame = bounds, Contents = MistMask(i) };
                using var wisp = new CALayer
                {
                    Frame = bounds, Mask = mask, Opacity = 0,
                    BackgroundColor = (i == 0 ? outer : inner).ToPlatform().CGColor
                };
                flow.AddSublayer(wisp);
                double cycle = RefreshMist.Cycle(i);
                float peak = RefreshMist.Peak(i);
                float sign = i == 0 ? 1 : -1;
                float x = sign * RefreshMist.TravelX * (float)bounds.Width;
                float y = sign * RefreshMist.TravelY * (float)bounds.Height;
                Repeat(wisp, "transform.translation.x", cycle, 0, (0, x), (cycle, -x));
                Repeat(wisp, "transform.translation.y", cycle, 0, (0, y), (cycle, -y));
                Repeat(wisp, "opacity", cycle, 0, (0, 0), (cycle * (i == 0 ? .22 : .43), peak),
                    (.70 * cycle, peak * .68f), (cycle, 0));
            }
        }

        private void ClearPaint()
        {
            StopMistFlow();
            _generation++;
            _wash?.RemoveFromSuperLayer();
            _wash?.Dispose();
            _wash = null;
            _queuedMask = null;
            ClearQueueDots();
            _refreshLabel?.RemoveFromSuperview();
            _refreshLabel?.Dispose();
            _refreshLabel = null;
        }

        internal void Stop()
        {
            ClearPaint();
            showInfo(true, false);
        }

        internal void Complete(bool failed, Action? finished = null)
        {
            int version = _generation;
            StopMistFlow();
            // A fast CLI response can arrive mid-spread. Hold that frame through the checkmark.
            if (_wash?.Sublayers is { } pigments)
            {
                CATransaction.Begin();
                CATransaction.DisableActions = true;
                foreach (var pigment in pigments)
                {
                    if (pigment.Mask is not { } mask || mask.PresentationLayer is not { } current) continue;
                    mask.ContentsRect = current.ContentsRect;
                    mask.RemoveAnimation(Spread);
                }
                CATransaction.Commit();
            }
            if (_refreshLabel is { } label)
            {
                label.Text = failed ? LocalizationManager.Text("workspace.refresh_failed") : "✓";
                label.TextColor = AppPalette.Get(failed ? "Danger" : "Success").ToPlatform();
                if (!failed)
                {
                    label.Font = RefreshFonts.Check;
                    if (!UIAccessibility.IsReduceMotionEnabled)
                    {
                        using var pop = CABasicAnimation.FromKeyPath("transform.scale");
                        pop.From = NSNumber.FromFloat(.56f);
                        pop.To = NSNumber.FromFloat(1);
                        pop.Duration = CardMotion.Check;
                        pop.TimingFunction = CAMediaTimingFunction.FromControlPoints(.2f, 1.65f, .4f, 1);
                        label.Layer.AddAnimation(pop, "quota.check");
                    }
                }
            }
            host.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(failed ? CardMotion.FailedMs : CardMotion.CompletedMs), () =>
            {
                if (version != _generation) return;
                showInfo(true, true);
                if (_refreshLabel != null) FadeOut(_refreshLabel.Layer, CardMotion.LabelFade);
                if (_wash != null) FadeOut(_wash, CardMotion.Reveal);
                host.Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(CardMotion.Reveal + .01), () =>
                {
                    if (version != _generation) return;
                    ClearPaint();
                    finished?.Invoke();
                });
            });
        }

        private static void FadeOut(CALayer layer, double seconds)
        {
            float from = layer.Opacity;
            layer.Opacity = 0;
            if (UIAccessibility.IsReduceMotionEnabled) return;
            using var fade = CABasicAnimation.FromKeyPath("opacity");
            fade.From = NSNumber.FromFloat(from);
            fade.To = NSNumber.FromFloat(0);
            fade.Duration = seconds;
            layer.AddAnimation(fade, "quota.fade");
        }

        // Returns true when the gauge sweep should run alongside the ink.
        internal bool Start(bool running, Color outerInk, Color? innerInk)
        {
            if (!host.IsLoaded || host.Handler?.PlatformView is not UIView view ||
                view.Bounds.Width <= 0 || view.Bounds.Height <= 0) return false;
            var bounds = view.Bounds;
            // Promote the existing queued wash in place, including its label.
            if (!running || _queuedMask == null || _wash?.Frame != bounds)
                ClearPaint();

            showInfo(false, false);
            if (_refreshLabel == null)
            {
                _refreshLabel = new UILabel(new CGRect(bounds.Width / 2 - 80, bounds.Height / 2 - 18, 160, 36))
                {
                    TextAlignment = UITextAlignment.Center,
                    UserInteractionEnabled = false, AdjustsFontSizeToFitWidth = true
                };
                view.AddSubview(_refreshLabel);
            }
            _refreshLabel.Text = LocalizationManager.Text(running ? "workspace.card_refreshing" : "workspace.card_queued");
            _refreshLabel.Font = running ? RefreshFonts.Running : RefreshFonts.Queued;
            _refreshLabel.TextColor = AppPalette.Get(running ? "TextPrimary" : "TextSecondary").ToPlatform();

            if (_wash == null)
            {
                _wash = new CALayer { Frame = bounds, Opacity = .22f };
                view.Layer.InsertSublayer(_wash, 0);
            }
            var wash = _wash;
            // Every track starts with its own pigment. Composite before applying
            // overall opacity so overlapping washes don't double the brightness.
            CALayer AddPigment(Color color, float opacity)
            {
                var mask = new CALayer { Frame = bounds };
                using var pigment = new CALayer
                {
                    Frame = bounds, BackgroundColor = color.ToPlatform().CGColor,
                    Opacity = opacity, Mask = mask
                };
                wash.AddSublayer(pigment);
                return mask;
            }
            if (!running)
            {
                if (!UIAccessibility.IsReduceMotionEnabled)
                    Repeat(wash, "opacity", RefreshMist.Wait, 0, (0, .14f), (RefreshMist.Wait / 2, .30f), (RefreshMist.Wait, .14f));
                _queuedMask = AddPigment(AppPalette.Get("TextMuted"), .72f);
                InkMask.Outer.Apply(_queuedMask, animate: false);
                AddQueueDots(_refreshLabel);
                return false;
            }
            StopMistFlow();
            ClearQueueDots();
            var neutral = _queuedMask;
            _queuedMask = null;
            var outer = AddPigment(outerInk, 1);
            var inner = innerInk != null ? AddPigment(innerInk, .82f) : null;
            CATransaction.Begin();
            CATransaction.DisableActions = true;
            if (neutral != null) InkMask.Outer.Apply(neutral, neutral: true);
            InkMask.Outer.Apply(outer);
            if (inner != null) InkMask.Inner.Apply(inner);
            CATransaction.Commit();
            if (UIAccessibility.IsReduceMotionEnabled) return false;
            StartMistFlow(view.Layer, bounds, outerInk, innerInk ?? AppPalette.Get("Accent"));
            return true;
        }

        private void AddQueueDots(UILabel label)
        {
            if (UIAccessibility.IsReduceMotionEnabled) return;

            var dots = _queueDots = new CALayer { Frame = label.Bounds };
            label.Layer.AddSublayer(dots);
            var color = AppPalette.Get("Accent").ToPlatform();
            for (int i = 0; i < 3; i++)
            {
                using var dot = new CALayer
                {
                    Frame = new CGRect(label.Bounds.Width / 2 - 2 + (i - 1) * 10, label.Bounds.Height - 5, 4, 4),
                    BackgroundColor = color.CGColor, CornerRadius = 2, Opacity = .24f
                };
                dots.AddSublayer(dot);
                using var pulse = CABasicAnimation.FromKeyPath("opacity");
                pulse.From = NSNumber.FromFloat(.24f);
                pulse.To = NSNumber.FromFloat(.95f);
                pulse.Duration = CardMotion.QueuePulse;
                pulse.TimeOffset = (2 - i) * .23;
                pulse.AutoReverses = true;
                pulse.RepeatCount = float.PositiveInfinity;
                pulse.TimingFunction = CAMediaTimingFunction.FromName(CAMediaTimingFunction.EaseInEaseOut);
                dot.AddAnimation(pulse, "quota.wait");
            }
        }

        private void ClearQueueDots()
        {
            _queueDots?.RemoveFromSuperLayer();
            _queueDots?.Dispose();
            _queueDots = null;
        }
    }
}
