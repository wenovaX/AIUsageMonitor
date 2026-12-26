using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    private static readonly CGImage?[] MistMasks = new CGImage?[2];

    private static CGImage MistMask(int layer)
    {
        if (MistMasks[layer] is { } cached) return cached;
        var alpha = RefreshMist.Masks[layer];
        using var context = new CGBitmapContext(IntPtr.Zero, RefreshMist.Width, RefreshMist.Height,
            8, RefreshMist.Width, null, CGImageAlphaInfo.Only);
        System.Runtime.InteropServices.Marshal.Copy(alpha, 0, context.Data, alpha.Length);
        return MistMasks[layer] = context.ToImage()!;
    }

    private sealed partial class InkMask
    {
        // Shared vertical strips of alpha-only masks. Each card supplies its own colors.
        private CGImage? _pigment, _neutral;
        private static readonly NSValue[] Frames = Enumerable.Range(0, Steps + 1)
            .Select(i => NSValue.FromCGRect(Rect(i))).ToArray();

        // Reproduce round(SinOut(t) * Steps) with discrete frame boundaries.
        private static readonly NSNumber[] Times = Enumerable.Range(0, Steps + 1)
            .Select(i => NSNumber.FromDouble(i == 0 ? 0 : Math.Asin((i - .5) / Steps) * 2 / Math.PI)).ToArray();

        private static CGRect Rect(int i) => new(0, (double)i / (Steps + 1), 1, 1d / (Steps + 1));

        internal void Apply(CALayer mask, bool neutral = false, bool animate = true)
        {
            mask.Contents = neutral ? _neutral ??= CreateStrip(true) : _pigment ??= CreateStrip(false);
            mask.ContentsRect = Rect(Steps);
            if (!animate || UIAccessibility.IsReduceMotionEnabled) return;

            using var spread = CAKeyFrameAnimation.FromKeyPath("contentsRect");
            spread.CalculationMode = "discrete";
            spread.Values = Frames;
            spread.KeyTimes = Times;
            spread.Duration = CardMotion.SpreadMs / 1000d;
            mask.AddAnimation(spread, Spread);
        }

        private CGImage CreateStrip(bool neutral)
        {
            using var context = new CGBitmapContext(IntPtr.Zero, Width, Height * (Steps + 1),
                8, Width, null, CGImageAlphaInfo.Only);
            var pixels = new byte[Field.Length];
            for (int step = 0; step <= Steps; step++)
            {
                for (int i = 0; i < Field.Length; i++)
                {
                    float density = Field[i].Density;
                    float a = Coverage(i, step);
                    // Keep the waiting mist until pigment covers this pixel.
                    if (neutral) a = (1 - a) / Math.Max(.001f, 1 - density * a);
                    pixels[i] = (byte)(255 * density * a);
                }
                System.Runtime.InteropServices.Marshal.Copy(pixels, 0, context.Data + step * pixels.Length, pixels.Length);
            }
            return context.ToImage()!;
        }
    }
}
