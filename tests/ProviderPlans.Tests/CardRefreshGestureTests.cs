using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using static AIUsageMonitor.Views.CardRefreshGesture.Result;

internal static class CardRefreshGestureTests
{
    internal static void Run()
    {
        var g = new CardRefreshGesture();
        var a = (AiProvider.Codex, "a");
        if (g.Click(a, 10, 30, 0) != Started || g.Click(a, 12, 31, 150) != Continued ||
            g.Click(a, 11, 30, 320) != Refresh || g.Click(a, 10, 30, 390) != Started)
            throw new Exception("Three secondary taps should refresh once");
        if (g.Click((AiProvider.Antigravity, "a"), 10, 30, 410) != Started ||
            g.Click((AiProvider.Antigravity, "b"), 10, 30, 450) != Started ||
            g.Click(a, 10, 30, 460) != Started || g.Click(a, 10, 49, 500) != Started ||
            g.Click(a, 10, 49, 1010) != Continued || g.Click(a, 10, 49, 1170) != Started)
            throw new Exception("Different targets, movement or a slow sequence must not refresh");
        g = default;
        if (g.Click(a, 10, 49, 1200) != Started)
            throw new Exception("Dismissing the menu should reset the gesture");
        Console.WriteLine("PASS secondary triple-click, target identity, movement, timeout and cancellation");
    }
}
