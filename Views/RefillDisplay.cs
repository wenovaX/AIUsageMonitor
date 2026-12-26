#if MACCATALYST
using DigitPath = CoreGraphics.CGPath;
#else
using DigitPath = Microsoft.Maui.Graphics.PathF;
#endif

namespace AIUsageMonitor.Views;

// Small monoline clock face. Both renderers build the same strokes when the
// displayed unit changes, without measuring or rotating text on animation frames.
internal static class RefillDisplay
{
#if WINDOWS
    internal const float Scale = 1.22f;
#else
    internal const float Scale = 1.46f;
#endif
    internal static PointF Center(PointF tip, int length, float width, int row, PointF? inner)
    {
        float half = HalfWidth(length) * Scale;
        float min = tip.Y <= WorkspaceGaugeDrawable.Inset + WorkspaceGaugeDrawable.Gap
            ? WorkspaceGaugeDrawable.Start + half : WorkspaceGaugeDrawable.End + half + 1;
        // Reserve the outer readout's width when the two tips share the right edge.
        float right = width - half - 4 - row * WorkspaceGaugeDrawable.Gap;
        float x = Math.Max(min, Math.Min(tip.X, right));
        float y = tip.Y;
        // Two adjacent vertical tracks are closer than the widest pair of labels.
        // Keep the measured trails fixed and stagger only the outer readout.
        if (row == 0 && inner is { } other && Math.Abs(other.X - x) < half + (HalfWidth(3) + 4) * Scale)
        {
            float gap = 12.5f * Scale;
            if (Math.Abs(y - other.Y) < gap) y = other.Y + (y < other.Y ? -gap : gap);
        }
        return new(x, y);
    }

    // The last few minutes share a baseline with the percentage. Keep the
    // bright streak clear of the text and let only the softest edge reach it.
    internal static float TextClearance(PointF center) =>
        center.Y <= WorkspaceGaugeDrawable.Inset + WorkspaceGaugeDrawable.Gap
            ? float.PositiveInfinity : (center.X - (WorkspaceGaugeDrawable.End - 6)) / Scale;

    internal static float HalfWidth(int length) => length == 3 ? 9.5f : 6.75f;

    // The comet follows the outside of the glyphs so the time never flickers.
    internal static PointF Orbit(float half, float turn)
    {
        float angle = MathF.Tau * turn;
        return new((half + .45f) * MathF.Sin(angle), -5.65f * MathF.Cos(angle));
    }

    internal const float CoreWidth = 1.2f;
    internal static float Bloom(float light, bool lightTheme) =>
        (.22f + .78f * light) * (lightTheme ? .42f : 1);

    internal static DigitPath Create(string label)
    {
        var path = new DigitPath();
        float x = label.Length == 3 ? -7.5f : -4.75f;
        void Move(float u, float v)
        {
#if MACCATALYST
            path.MoveToPoint(x + u, v - 3.5f);
#else
            path.MoveTo(x + u, v - 3.5f);
#endif
        }
        void Line(float u, float v)
        {
#if MACCATALYST
            path.AddLineToPoint(x + u, v - 3.5f);
#else
            path.LineTo(x + u, v - 3.5f);
#endif
        }

        foreach (char c in label)
        {
            switch (c)
            {
                case '0':
                    Move(1,0); Line(2.5f,0); Line(3.5f,1); Line(3.5f,6); Line(2.5f,7);
                    Line(1,7); Line(0,6); Line(0,1); Line(1,0);
                    break;
                case '1':
                    Move(0,1.5f); Line(2,0); Line(2,7); Move(.5f,7); Line(3.5f,7);
                    break;
                case '2':
                    Move(0,1); Line(1,0); Line(2.5f,0); Line(3.5f,1); Line(3.5f,2.5f);
                    Line(0,6); Line(0,7); Line(3.5f,7);
                    break;
                case '3':
                    Move(0,0); Line(3.5f,0); Line(1,3); Line(2.5f,3); Line(3.5f,4);
                    Line(3.5f,6); Line(2.5f,7); Line(1,7); Line(0,6);
                    break;
                case '4':
                    Move(2.5f,7); Line(2.5f,0); Line(0,4); Line(0,5); Line(3.5f,5);
                    break;
                case '5':
                    Move(3.5f,0); Line(0,0); Line(0,3); Line(2.5f,3); Line(3.5f,4);
                    Line(3.5f,6); Line(2.5f,7); Line(0,7);
                    break;
                case '6':
                    Move(3,0); Line(1,0); Line(0,1); Line(0,6); Line(1,7); Line(2.5f,7);
                    Line(3.5f,6); Line(3.5f,4); Line(2.5f,3); Line(0,3);
                    break;
                case '7':
                    Move(0,0); Line(3.5f,0); Line(1,7);
                    break;
                case '8':
                case '9':
                    Move(3.5f,3.5f); Line(1,3.5f); Line(0,2.5f); Line(0,1); Line(1,0);
                    Line(2.5f,0); Line(3.5f,1); Line(3.5f,6); Line(2.5f,7); Line(1,7);
                    if (c == '8') { Line(0,6); Line(0,4.5f); Line(1,3.5f); }
                    break;
                case 'm':
                    Move(0,7); Line(0,3); Line(3.5f,3); Line(4,3.5f); Line(4,7);
                    Move(2,3); Line(2,7);
                    break;
                case 'h':
                    Move(0,0); Line(0,7); Move(0,4); Line(1,3); Line(2.5f,3); Line(3.5f,4); Line(3.5f,7);
                    break;
                case 'd':
                    Move(3.5f,0); Line(3.5f,7); Line(1,7); Line(0,6); Line(0,4); Line(1,3); Line(3.5f,3);
                    break;
            }
            x += 5.5f;
        }
        return path;
    }
}
