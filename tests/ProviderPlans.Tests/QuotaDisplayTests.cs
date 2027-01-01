using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using static AIUsageMonitor.Services.QuotaWindows;

internal static class QuotaDisplayTests
{
    internal static void Run()
    {
        var now = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var due = LocalizationManager.Text("workspace.reset_due_mac");
        var five = new ProviderQuota("primary", 15, 100, now, Label: "5h", WindowDurationSeconds: FiveHourWindow);
        var week = new ProviderQuota("secondary", 65, 100, now.AddDays(2), Label: "Weekly", WindowDurationSeconds: WeeklyWindow);
        var account = new ProviderAccount(AiProvider.Codex, "dummy", "Sample", false, null, [five, week]);
        var before = now.AddTicks(-1);
        if (QuotaDisplay.CompactRemaining(account.Quotas, before) != "85% / 35%" ||
            QuotaDisplay.CompactRemaining(account.Quotas, now) != $"{due} / 35%")
            throw new Exception("Compact tray must mask just the expired window at the reset boundary");

        var rows = QuotaDisplay.MenuQuotas(account, now).ToArray();
        if (rows[0] != ("5h", due, "") || rows[1].Remaining != "35%" ||
            QuotaDisplay.DescribeWindow(five, rows[0].Remaining, rows[0].Countdown) != $"5h {due}" ||
            QuotaDisplay.DescribeWindow(week, rows[1].Remaining, rows[1].Countdown) != $"Weekly 35% {rows[1].Countdown}")
            throw new Exception("Menu and accessible tooltip must show each period once, without expired percentages");

        var cached = five with { Scope = "gemini", Label = null, Used = 22, CachedUntil = now.AddHours(1) };
        var cloud = account with { Provider = AiProvider.Antigravity, Quotas = [cached] };
        var lines = new List<string>();
        QuotaDisplay.AppendMenuAccount(lines, cloud, cloud.DisplayName, null, now);
        if (lines[1] != $"=Gemini · 5h\t{due}\t" ||
            QuotaDisplay.Countdown(cloud, cloud.Quotas, cached, before) != LocalizationManager.Text("workspace.quota_cached") ||
            QuotaDisplay.RemainingLabel(cached, before) != "78%" ||
            QuotaDisplay.RemainingLabel(cached with { ResetsAt = null, CachedUntil = now }, now) != "" ||
            QuotaDisplay.RemainingLabel(five with { ResetsAt = now.AddHours(5), Used = 8 }, now) != "92%" ||
            QuotaDisplay.RemainingLabel(five with { ResetsAt = null }, now) != "85%")
            throw new Exception("Reset and cache expiry must invalidate independently, and a fresh response must recover");

        var disabled = cached with { Disabled = true, Limit = 0, Used = 0, ResetsAt = null };
        var exhausted = cached with { WindowDurationSeconds = WeeklyWindow, Used = 100 };
        if (QuotaDisplay.DisabledWindowLabel(disabled, [exhausted], before) != LocalizationManager.Text("workspace.weekly_exhausted_mac") ||
            QuotaDisplay.DisabledWindowLabel(disabled, [exhausted], now) != LocalizationManager.Text("workspace.disabled_window_mac"))
            throw new Exception("An expired weekly limit must not keep declaring the short limit exhausted");
        var hours = week with { Used = 100, ResetsAt = now.AddHours(23).AddMinutes(23) };
        var days = week with { Used = 0, ResetsAt = now.AddDays(23).AddHours(23) };
        if (QuotaDisplay.Countdown(account, [hours], hours, now, compact: true) != "In 23h 23m" ||
            QuotaDisplay.Countdown(account, [hours], hours, now) != "Ready in 23h 23m" ||
            QuotaDisplay.Countdown(account, [days], days, now, compact: true) != "In 23d 23h")
            throw new Exception("Keep both time units and use the shorter prefix only on compact cards");
        LocalizationManager.Initialize("ko");
        try
        {
            if (QuotaDisplay.Countdown(account, [hours], hours, now, compact: true) != "23시간 23분 후" ||
                QuotaDisplay.Countdown(account, [days], days, now, compact: true) != "23일 23시간 후")
                throw new Exception("Korean card countdown lost units or reset suffix");
        }
        finally { LocalizationManager.Initialize("en"); }
        Console.WriteLine("PASS per-window expiry, cache, recovery, compact tray and accessible quota labels");
    }
}
