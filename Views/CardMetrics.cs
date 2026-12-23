namespace AIUsageMonitor.Views;

internal static class CardMetrics
{
#if WINDOWS
    internal const int Width = 214, Height = 114, Rows = 2;
    internal const int Spacing = 3, PitchX = Width + 2 * Spacing, PitchY = Height + 2 * Spacing;
    internal const int Left = 5, Right = 3, Vertical = 5;
    internal const int RowInset = 4, RowHeight = 18, ColumnGap = 3;
    internal const int ActionHeight = 18;
    internal const int NameFont = 15, ValueFont = 13, LabelFont = 12;
#else
    internal const int Width = 266, Height = 138, Rows = 2;
    internal const int Spacing = 6, PitchX = Width + 2 * Spacing, PitchY = Height + 2 * Spacing;
    internal const int Left = 8, Right = 4, Vertical = 7;
    internal const int RowInset = 4, RowHeight = 22, ColumnGap = 4;
    internal const int ActionHeight = 20;
    internal const int NameFont = 18, ValueFont = 16, LabelFont = 14;
#endif
    internal const int CornerRadius = 17;
}

// Core Animation uses seconds. MAUI animation scheduling uses milliseconds.
internal static class CardMotion
{
#if WINDOWS
    private static readonly Windows.UI.ViewManagement.UISettings Settings = new();
    internal static bool Enabled => Settings.AnimationsEnabled;
#endif
    internal const double Selection = .14, DrawerOpen = .145, DrawerSwitch = .105, Popup = .115, Hide = .085;
    internal const double Reveal = .32, Check = .27, LabelFade = .15, QueuePulse = .76, Sweep = 2.15;
    internal const double RefillPulse = 1.1, Drift = 2.6, FastDrift = 1.65;
    internal const double RefillBreath = .94, RefillBreathNear = .78;
    internal const float HaloMinScale = .66f, HaloMaxScale = 1.16f;
    internal const uint FillMs = 270, SpreadMs = 820, MistMs = 8800;
    internal const int CompletedMs = 330, FailedMs = 650;
    internal const int LetterStartMs = 95, LetterStepMs = 48, NameMinMs = 300, NameMaxMs = 640;
}
