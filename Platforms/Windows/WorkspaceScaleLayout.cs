using Microsoft.Maui.Layouts;

namespace AIUsageMonitor.Views;

// Size against the client area in DIPs. WinUI already accounts for monitor DPI.
internal sealed class WorkspaceScaleLayout : Microsoft.Maui.Controls.Layout
{
    internal WorkspaceScaleLayout(Grid root)
    {
        root.AnchorX = root.AnchorY = 0;
        Children.Add(root);
    }

    protected override ILayoutManager CreateLayoutManager() => new Manager((Grid)Children[0]);

    private sealed class Manager(Grid root) : ILayoutManager
    {
        // Keep the four-column workspace down to the minimum window. Beyond
        // the normal width, use extra space for more cards instead of zooming.
        private static double ScaleFor(double width) => Math.Clamp(width / 1120, .74, 1);

        public Size Measure(double widthConstraint, double heightConstraint)
        {
            double scale = ScaleFor(widthConstraint);
            var size = ((IView)root).Measure(widthConstraint / scale, heightConstraint / scale);
            return new Size(size.Width * scale, size.Height * scale);
        }

        public Size ArrangeChildren(Rect bounds)
        {
            double scale = ScaleFor(bounds.Width);
            root.Scale = scale;
            ((IView)root).Arrange(new Rect(bounds.X, bounds.Y, bounds.Width / scale, bounds.Height / scale));
            return bounds.Size;
        }
    }
}
