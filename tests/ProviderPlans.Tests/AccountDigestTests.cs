using AIUsageMonitor.Models;
using AIUsageMonitor.Services;
using static AIUsageMonitor.Services.QuotaWindows;

internal static class AccountDigestTests
{
    internal static void Run(DateTimeOffset now)
    {
        var soon = now.AddHours(1);
        var later = now.AddDays(3);
        var codex = new CodexAccount
        {
            last_updated = now.LocalDateTime, PrimaryWindowSeconds = FiveHourWindow,
            PrimaryResetAt = soon.ToUnixTimeSeconds(), primaryUsedPercent = 30,
            SecondaryWindowSeconds = WeeklyWindow, secondaryWindowLabel = "Weekly",
            SecondaryResetAt = later.ToUnixTimeSeconds(), secondaryUsedPercent = 100
        };
        void ExpectCodex(bool available, int used, DateTimeOffset reset)
        {
            var expected = new AccountDigestEntry("Codex", 1, used, available, reset.ToUnixTimeSeconds());
            if (AccountDigest.Build([codex], [], now).Single() != expected)
                throw new Exception("Wrong Codex blocking window");
        }
        ExpectCodex(false, 100, later);
        codex.primaryUsedPercent = 100;
        ExpectCodex(false, 100, later);
        codex.SecondaryResetAt = 0;
        if (AccountDigest.Build([codex], [], now).Count != 0)
            throw new Exception("Unknown weekly reset must suppress a shorter reminder");
        codex.SecondaryResetAt = later.ToUnixTimeSeconds();
        codex.secondaryUsedPercent = 50;
        ExpectCodex(false, 100, soon);
        codex.primaryUsedPercent = 10;
        ExpectCodex(true, 50, later);
        codex.IsTrialExpired = true;
        if (AccountDigest.Build([codex], [], now).Count != 0)
            throw new Exception("Expired trial announced");

        ModelQuotaInfo Window(int period, int remaining, DateTimeOffset reset, string name = "Gemini") => new()
        {
            ModelId = name, display_name = name, WindowDurationSeconds = period,
            percentage = remaining, ResetAt = reset
        };
        var agy = new CloudAccount
        {
            last_updated = now.LocalDateTime, plan_type = "Pro",
            quotas = [Window(FiveHourWindow, 0, soon), Window(WeeklyWindow, 0, later),
                      Window(WeeklyWindow, 80, soon, "Claude")]
        };
        void ExpectAgy(bool available, int used, DateTimeOffset reset)
        {
            var expected = new AccountDigestEntry("Antigravity", 1, used, available, reset.ToUnixTimeSeconds());
            if (AccountDigest.Build([], [agy], now).Single() != expected)
                throw new Exception("Wrong Gemini blocking window");
        }
        ExpectAgy(false, 100, later);
        agy.quotas[0].Disabled = true;
        ExpectAgy(false, 100, later);
        agy.quotas[0].Disabled = false;
        agy.quotas[1].percentage = 90;
        ExpectAgy(false, 100, soon);
        agy.quotas[0].percentage = 50;
        agy.quotas[2].percentage = 0;
        ExpectAgy(true, 50, soon);
        foreach (var markInvalid in new Action<CloudAccount>[]
        {
            a => a.HasError = true, a => a.HasCredentialConflict = true,
            a => a.IsRefreshing = true, a => a.IsRefreshQueued = true,
            a => a.last_updated = null
        })
        {
            var invalid = new CloudAccount { last_updated = now.LocalDateTime, quotas = agy.quotas };
            markInvalid(invalid);
            if (AccountDigest.Build([], [invalid], now).Count != 0)
                throw new Exception("Unverified account announced");
        }
        agy.quotas[0].ResetAt = now;
        if (AccountDigest.Build([], [agy], now).Count != 0)
            throw new Exception("An elapsed window must be refreshed before announcing availability");
        agy.quotas.RemoveAt(0);
        agy.quotas.RemoveAt(0);
        if (AccountDigest.Build([], [agy], now).Count != 0)
            throw new Exception("External-only model scheduled a Gemini alert");
        Console.WriteLine("PASS Codex and Gemini effective reset, expired trials, errors and external models");
    }
}
