using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal static class CardMetrics
{
#if WINDOWS
    internal const int Width = 212, Height = 110, Rows = 2;
    internal const int Spacing = 4, PitchX = Width + 2 * Spacing, PitchY = Height + 2 * Spacing;
    internal const int Left = 6, Right = 3, Vertical = 5;
    internal const int RowInset = 4, RowHeight = 18, ColumnGap = 3;
    internal const int ActionHeight = 18;
    internal const int CornerRadius = 14;
    internal const int NameFont = 15, ValueFont = 13, LabelFont = 12;
#else
    internal const int Width = 266, Height = 138, Rows = 2;
    internal const int Spacing = 6, PitchX = Width + 2 * Spacing, PitchY = Height + 2 * Spacing;
    internal const int Left = 8, Right = 4, Vertical = 7;
    internal const int RowInset = 4, RowHeight = 22, ColumnGap = 4;
    internal const int ActionHeight = 20;
    internal const int NameFont = 18, ValueFont = 16, LabelFont = 14;
    internal const int CornerRadius = 17;
#endif
}

// Urgency uses wall time, independent of the quota window and amount consumed.
internal readonly record struct RefillCue(float Light, string GlowRole, string DigitRole)
{
    internal static RefillCue For(TimeSpan? remaining)
    {
        double minutes = remaining?.TotalMinutes ?? 0;
        return minutes switch
        {
            <= 0 => default,
            <= 10 => new(1 - .10f * (float)(minutes / 10), "RefillOrange", "RefillOrangeText"),
            <= 60 => new(.82f - .18f * (float)((minutes - 10) / 50), "RefillGold", "RefillGoldText"),
            <= 1440 => new(.54f - .20f * (float)((minutes - 60) / 1380), "RefillTeal", "RefillTealText"),
            _ => new(.10f + .12f * (float)(1440 / minutes), "GaugeRefillGlow", "GaugeRefillStar")
        };
    }

    // Core Animation bakes the cue into keyframes. Keep tiny clock changes
    // within a visual step without rounding across a colour boundary.
    internal RefillCue KeyframeCue => this with { Light = MathF.Round(Light, 2) };

    internal double Cycle => 18 - 11 * Light;
    internal double TailDelay => .095 + .185 * Light;
    internal float OrbitScale => .96f + .23f * Light;
    internal float HeadRadius => 1.25f + 1.15f * Light;
    internal float TailWidth => 1.25f + 1.5f * Light;
    internal float PeakScale => 1.12f + .58f * Light;
    internal float PeakOpacity => .42f + .58f * Light;
    internal float FlareWidth => 3 + 21 * Light * Light;
}

internal readonly record struct RefillMark(float Fraction, float Strength, float? Pulse, bool Moving, string? Label, RefillCue Cue)
{
    internal static RefillMark For(ProviderQuota quota, DateTimeOffset now)
    {
        var label = ProviderQuotaSummary.RefillLabel(quota, now);
        if (label == null) return default;
        var pulse = ProviderQuotaSummary.RefillPulseProgress(quota, now);
        return new(ProviderQuotaSummary.RemainingRefillFraction(quota, now),
            ProviderQuotaSummary.RefillStrength(quota), pulse,
            quota.Used >= quota.Limit * .5 || pulse.HasValue, label, RefillCue.For(quota.ResetsAt - now));
    }

    internal bool Visible => Fraction > 0 && Label != null;
    internal bool HasGlow => Visible && Strength > 0;
    internal bool HasTrail => Visible && Strength > .12f;
    internal bool Drift => HasTrail && Moving;
    internal float TrailWidth => 1 + Strength * (.8f + .45f * (Pulse ?? 0));
    internal float TrailOpacity => Strength * (.82f + .18f * (Pulse ?? 0));
    internal double DriftPeriod => (Pulse.HasValue ? CardMotion.FastDrift : CardMotion.Drift)
        + 1.6 * (1 - Strength);
}

// Core Animation uses seconds. MAUI animation scheduling uses milliseconds.
internal static class CardMotion
{
#if WINDOWS
    internal static readonly Windows.UI.ViewManagement.UISettings Settings = new();
#if DOCUMENTATION_PREVIEW
    internal static bool? PreviewMotion;
    internal static bool Enabled => PreviewMotion ?? Settings.AnimationsEnabled;
#else
    internal static bool Enabled => Settings.AnimationsEnabled;
#endif
#endif
    internal const double Selection = .14, DrawerOpen = .145, DrawerSwitch = .105, Popup = .115, Hide = .085;
    internal const double Reveal = .32, Check = .27, LabelFade = .15, QueuePulse = .76, Sweep = 2.15;
    internal const double Drift = 2.6, FastDrift = 1.65;
    // Leave enough time for the longest comet tail to clear before the pause.
    internal const double FlashPeak = .10, FlashFade = .32, BurstEnd = .96;
    internal const double LapStart = .07, LapDuration = .60;
    internal static float Flash(double t) => t switch
    {
        <= 0 or >= BurstEnd => 0,
        < FlashPeak => (float)(t / FlashPeak),
        < FlashFade => 1 - .7f * (float)((t - FlashPeak) / (FlashFade - FlashPeak)),
        _ => .3f * (float)((BurstEnd - t) / (BurstEnd - FlashFade))
    };
    internal static float Lap(double t) => (float)Math.Clamp((t - LapStart) / LapDuration, 0, 1);
    internal const uint FillMs = 270, SpreadMs = 820, MistMs = 8800;
    internal const int CompletedMs = 330, FailedMs = 650;
    internal const int LetterStartMs = 95, LetterStepMs = 48, NameMinMs = 300, NameMaxMs = 640;
}
