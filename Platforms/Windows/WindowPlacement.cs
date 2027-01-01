namespace AIUsageMonitor.PlatformImplementations;

// AppWindow and WorkArea use physical pixels. Only MAUI's minimums are in DIPs.
internal readonly record struct WindowPlacement(int X, int Y, int Width, int Height, double MinWidth, double MinHeight)
{
    internal static WindowPlacement Fit(int x, int y, int width, int height,
        int left, int top, int workWidth, int workHeight, double scale)
    {
        var minWidth = Math.Min(850, Math.Floor(workWidth / scale));
        var minHeight = Math.Min(700, Math.Floor(workHeight / scale));
        width = Math.Clamp(width, (int)Math.Round(minWidth * scale), workWidth);
        height = Math.Clamp(height, (int)Math.Round(minHeight * scale), workHeight);
        return new(Math.Clamp(x, left, left + workWidth - width),
            Math.Clamp(y, top, top + workHeight - height), width, height, minWidth, minHeight);
    }
}
