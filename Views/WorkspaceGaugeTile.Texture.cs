using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    // Rendering runs on the UI thread. Each platform copies the shared scratch
    // pixels before returning, so idle cards need no per-frame allocations.
    private sealed partial class HoverMist
    {
        private static readonly byte[] Pixels = new byte[Width * Height * 4];
        internal const int Width = 144, Height = 72;
        private static readonly float[] VerticalFade = CreateVerticalFade();

        private static float[] CreateVerticalFade()
        {
            var fade = new float[Height];
            for (int row = 0; row < Height; row++)
            {
                float y = row / (Height - 1f);
                fade[row] = Smooth(Math.Min(y, 1 - y) / .18f);
            }
            return fade;
        }

        internal static readonly float[] Noise = CreateNoise();

        private static float[] CreateNoise()
        {
            var random = new Random(73);
            return Enumerable.Range(0, 64 * 64).Select(_ => random.NextSingle() - .5f).ToArray();
        }

        private static float Smooth(float t)
        {
            t = Math.Clamp(t, 0, 1);
            return t * t * (3 - 2 * t);
        }

        internal static float Sample(float x, float y)
        {
            int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
            float u = Smooth(x - ix), v = Smooth(y - iy);
            int top = (iy & 63) * 64, bottom = ((iy + 1) & 63) * 64;
            int left = ix & 63, right = (ix + 1) & 63;
            float a = Noise[top + left] * (1 - u) + Noise[top + right] * u;
            float b = Noise[bottom + left] * (1 - u) + Noise[bottom + right] * u;
            return a * (1 - v) + b * v;
        }

        internal static byte[] Render(Color tint, float remaining, float phase)
        {
            var pixels = Pixels;
            float strength = .52f + .48f * remaining;
            float dx = MathF.Cos(phase), dy = MathF.Sin(phase);
            for (int col = 0; col < Width; col++)
            {
                float x = col / (Width - 1f);
                float side = Smooth(Math.Min(x, 1 - x) / .16f);
                float ripple = .075f * MathF.Sin(7 * x + phase * 2) + .04f * MathF.Cos(13 * x - phase);
                for (int row = 0; row < Height; row++)
                {
                    float y = row / (Height - 1f);
                    // Fade all four edges to zero, including at full quota and during crests.
                    float edge = side * VerticalFade[row];
                    float drift = Sample(3 * x + dx, 3 * y + dy);
                    float curl = Sample(6 * x - dy, 7 * (y + ripple) + drift * 2 + dx);
                    float detail = Sample(14 * x + dx, 17 * y + 2 * curl - dy);
                    float density = Smooth(.55f + drift + .55f * curl + .22f * detail);
                    // Empty quotas leave two drifting wisps. No vertical fill or waterline.
                    float alpha = strength * (.065f + .27f * density);
                    if (remaining <= 0)
                    {
                        float path = y + ripple + .16f * drift + .07f * curl;
                        float distance = Math.Min(Math.Abs(path - .36f), Math.Abs(path - .66f));
                        alpha = .025f + Smooth(1 - distance / .16f) * (.085f + .17f * density);
                    }
                    alpha *= edge * .425f;
                    int i = (row * Width + col) * 4;
                    WritePixel(pixels, i, tint, alpha);
                }
            }
            return pixels;
        }
    }

    private static void WritePixel(byte[] pixels, int i, Color tint, float alpha)
    {
#if WINDOWS
        // WinUI WriteableBitmap takes premultiplied BGRA.
        pixels[i] = (byte)(tint.Blue * alpha * 255);
        pixels[i + 1] = (byte)(tint.Green * alpha * 255);
        pixels[i + 2] = (byte)(tint.Red * alpha * 255);
#else
        pixels[i] = (byte)(tint.Red * 255);
        pixels[i + 1] = (byte)(tint.Green * 255);
        pixels[i + 2] = (byte)(tint.Blue * 255);
#endif
        pixels[i + 3] = (byte)(alpha * 255);
    }

    // Two soft, independent wisps. Bake noise once, then move the textures on
    // the compositor. Transparent margins contain the full travel inside the tile.
    private static class RefreshMist
    {
        internal const int Width = 112, Height = 56;
        internal const float TravelX = .15f, TravelY = .065f;
        internal const double Wait = 3.2;
        internal static double Cycle(int layer) => layer == 0 ? 2.25 : 3.1;
        internal static float Peak(int layer) => (layer == 0 ? .40f : .31f) * (AppPalette.IsLight ? .75f : 1);
        internal static readonly byte[][] Masks = [Create(0), Create(1)];

        private static byte[] Create(int layer)
        {
            var mask = new byte[Width * Height];
            for (int i = 0; i < mask.Length; i++)
            {
                float x = i % Width / (Width - 1f), y = i / Width / (Height - 1f);
                float edge = Fade((Math.Min(x, 1 - x) - TravelX) / .18f) *
                    Fade((Math.Min(y, 1 - y) - TravelY) / .21f);
                float cloud = HoverMist.Sample(4 * x + 9 * layer, 3 * y);
                float grain = HoverMist.Sample(x * 11 + cloud, y * 8 + layer);
                float fold = layer == 0 ? x : 1 - x;
                float axis = y - (.49f + .21f * MathF.Sin(fold * 8 + layer) + .32f * cloud);
                float plume = Fade(1 - Math.Abs(axis) / .38f);
                float density = Math.Clamp(.64f + .54f * cloud + .52f * grain, .1f, 1);
                mask[i] = (byte)(255 * edge * density * (.2f + .8f * plume));
            }
            return mask;
        }

        private static float Fade(float x)
        {
            x = Math.Clamp(x, 0, 1);
            return x * x * (3 - 2 * x);
        }
    }

    private sealed partial class InkMask
    {
        private const int Width = CardMetrics.Width / 2, Height = CardMetrics.Height / 2, Steps = 24;
        internal static readonly InkMask Outer = new(0), Inner = new(1);
        private readonly (float Distance, float Density)[] Field;

        private static float Fade(float t)
        {
            t = Math.Clamp(t, 0, 1);
            return t * t * (3 - 2 * t);
        }

        private InkMask(int track)
        {
            var field = new (float, float)[Width * Height];
            int offset = track * WorkspaceGaugeDrawable.Gap;
            int topY = CardMetrics.Vertical + WorkspaceGaugeDrawable.Inset + offset;
            int bottomY = CardMetrics.Height - topY;
            int rightX = CardMetrics.Width - CardMetrics.Right - WorkspaceGaugeDrawable.Inset - offset;
            for (int i = 0; i < field.Length; i++)
            {
                float x = 2 * (i % Width) + 1, y = 2 * (i / Width) + 1;
                float top = MathF.Max(0, WorkspaceGaugeDrawable.Start + CardMetrics.Left - x);
                float bottom = MathF.Max(0, WorkspaceGaugeDrawable.End + CardMetrics.Left - x);
                float dx = rightX - x;
                float dy = MathF.Max(0, MathF.Abs(y - Height) - (Height - topY));
                float distance = MathF.Min(MathF.Sqrt(dx * dx + dy * dy), MathF.Min(
                    MathF.Sqrt(top * top + (y - topY) * (y - topY)),
                    MathF.Sqrt(bottom * bottom + (y - bottomY) * (y - bottomY))));
                float cloud = HoverMist.Sample(x / 52 + track * 7, y / 43);
                float grain = HoverMist.Sample(x / 19 + cloud, y / 16) + .35f * HoverMist.Sample(x / 6, y / 7);
                float edge = Fade(MathF.Min(x, CardMetrics.Width - x) / 36) * Fade(MathF.Min(y, CardMetrics.Height - y) / 26);
                float density = Math.Clamp(.86f - distance / 245 + .42f * cloud + .22f * grain, .12f, 1);
                field[i] = (distance + (cloud * 30 + grain * 16) * Math.Min(distance / 28, 1),
                    density * edge);
            }
            Field = field;
        }

        private float Coverage(int i, int step) => step == 0 ? 0 : step == Steps ? 1 :
            Fade((step * 7 + 10 - Field[i].Distance) / 18);

#if WINDOWS
        internal const int StepCount = Steps;
        private static readonly byte[] Pixels = new byte[HoverMist.Width * HoverMist.Height * 4];

        internal static byte[] Render(double progress, Color outer, Color? inner, Color? neutral)
        {
            int step = (int)Math.Round(progress * Steps);
            for (int y = 0; y < HoverMist.Height; y++)
            for (int x = 0; x < HoverMist.Width; x++)
            {
                int i = y * Height / HoverMist.Height * Width + x * Width / HoverMist.Width;
                int offset = (y * HoverMist.Width + x) * 4;
                float a = Outer.Field[i].Density * Outer.Coverage(i, step);
                float b = inner == null ? 0 : Inner.Field[i].Density * Inner.Coverage(i, step) * .82f;
                a *= 1 - b;
                float c = neutral == null ? 0 : Outer.Field[i].Density * .72f * (1 - Outer.Coverage(i, step)) * (1 - b);
                var ink = inner ?? outer;
                Pixels[offset] = (byte)((outer.Blue * a + ink.Blue * b + (neutral?.Blue ?? 0) * c) * 56);
                Pixels[offset + 1] = (byte)((outer.Green * a + ink.Green * b + (neutral?.Green ?? 0) * c) * 56);
                Pixels[offset + 2] = (byte)((outer.Red * a + ink.Red * b + (neutral?.Red ?? 0) * c) * 56);
                Pixels[offset + 3] = (byte)((a + b + c) * 56);
            }
            return Pixels;
        }
#endif
    }
}
