using System.Text.Json;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using static AIUsageMonitor.Services.QuotaWindows;

internal static class AntigravityCacheTests
{
    internal static void Run()
    {
        var now = DateTimeOffset.UtcNow;
        ModelQuotaInfo Row(int? period, int value, string id = "agy-gemini") => new()
        {
            ModelId = id, display_name = "Gemini", WindowDurationSeconds = period,
            percentage = value, ResetAt = period == FiveHourWindow ? now.AddHours(2) : now.AddDays(3)
        };
        CloudAccount Saved() => new()
        {
            plan_type = "Pro", last_updated = now.AddMinutes(-15).LocalDateTime,
            quotas = [Row(FiveHourWindow, 71), Row(WeeklyWindow, 84)]
        };
        ModelQuotaInfo Meter(DateTimeOffset reset, double fraction, string id = "models/gemini-pro") => new()
        {
            ModelId = id, display_name = id, ResetAt = reset,
            RemainingFraction = fraction, percentage = (int)Math.Round(fraction * 100)
        };
        List<ModelQuotaInfo> Google() => [Meter(now.AddDays(2), 0.36)];
        static IReadOnlyList<ProviderQuota> Card(CloudAccount account) =>
            ProviderQuotaSummary.OverviewQuotas(ProviderAccountCatalog.Project(account, 1, false, false));

        var account = Saved();
        if (!AntigravityQuotaRules.ApplyQuotas(account, Google(), [], "Google AI Pro", now))
            throw new Exception("Missing cache diagnostic");
        account.last_updated = now.LocalDateTime;
        account = JsonSerializer.Deserialize<CloudAccount>(JsonSerializer.Serialize(account))!;
        var windows = Card(account);
        if (windows is not [{ WindowDurationSeconds: FiveHourWindow, Used: 29 },
                            { WindowDurationSeconds: WeeklyWindow, Used: 16 }] ||
            windows[0].CachedUntil != now.AddHours(2) || windows[1].CachedUntil != now.AddMinutes(285))
            throw new Exception("CLI outage erased a valid period or moved expiry");
        var projected = ProviderAccountCatalog.Project(account, 1, false, false);
        if (QuotaDisplay.MenuQuotas(projected, now).Any(q => q.Countdown != LocalizationManager.Text("workspace.quota_cached")))
            throw new Exception("Cached values shown as current");

        AntigravityQuotaRules.ApplyQuotas(account, Google(), [], "", now.AddMinutes(30));
        if (Card(account)[1].CachedUntil != now.AddMinutes(285)) throw new Exception("Sliding cache lifetime");
        AntigravityQuotaRules.ApplyQuotas(account, Google(), [], "", now.AddHours(2));
        if (Card(account) is not [{ WindowDurationSeconds: WeeklyWindow }]) throw new Exception("Short reset ignored");
        AntigravityQuotaRules.ApplyQuotas(account, Google(), [], "", now.AddHours(5));
        if (Card(account) is not [{ WindowDurationSeconds: null, Used: 64, CachedUntil: null }])
            throw new Exception("Expired cache hid current Google data");

        var expiring = Saved();
        expiring.quotas.RemoveAt(0);
        expiring.quotas[0].percentage = 0;
        AntigravityQuotaRules.ApplyQuotas(expiring, Google(), [], "Pro", now);
        var expires = now.AddMinutes(1);
        expiring.quotas.Single(q => q.CachedUntil.HasValue).CachedUntil = expires;
        var directory = new AccountDirectory([expiring, Saved()], []);
        var snapshots = new ProviderSnapshots();
        var before = snapshots.Read(directory, false, now);
        var after = snapshots.Read(directory, false, expires);
        if (ProviderQuotaSummary.OverviewQuotas(before[0]) is not [{ Used: 100 }] ||
            ProviderQuotaSummary.OverviewQuotas(after[0]) is not [{ Used: 64, CachedUntil: null }] ||
            !ReferenceEquals(before[1], after[1]) || !ReferenceEquals(after, snapshots.Read(directory, false, expires)))
            throw new Exception("Expiry must reproject just the expired account without an account update");

        var hidden = Saved();
        hidden.HiddenModels.Add("gEMINI");
        var notified = Saved();
        notified.quotas[0].CachedUntil = expires.ToOffset(TimeSpan.FromHours(9));
        var blocked = Saved();
        blocked.quotas[0].Disabled = true;
        blocked.quotas[1].CachedUntil = expires.AddTicks(-1);
        CloudAccount[] accounts = [hidden, notified, blocked];
        var justBefore = expires.AddTicks(-1);
        if (AccountDigest.Build([], accounts, justBefore).Count != 0 ||
            AccountDigest.Build([], accounts, expires) is not [{ AccountNumber: 2, UsagePercent: 16, IsAvailable: true }] ||
            AccountDigest.Build([], accounts, expires.AddHours(1)) is not [{ AccountNumber: 2, UsagePercent: 16 }] ||
            ProviderAccountCatalog.Project(notified, 1, true, false, justBefore).Quotas.Count != 2 ||
            ProviderAccountCatalog.Project(notified, 1, true, false, expires).Quotas is not [{ Used: 16 }] ||
            notified.quotas.Count != 2)
            throw new Exception("Digest announced cached, hidden or disabled data or lost fresh data at expiry");
        Console.WriteLine("PASS digest cache boundary, hidden and disabled rows, anonymous indices and retained data");
        AccountDigestTests.Run(now);

        account = Saved();
        AntigravityQuotaRules.ApplyQuotas(account, [Row(WeeklyWindow, 61, "gemini")], [], "", now);
        if (Card(account) is not [{ CachedUntil: not null }, { Used: 39, CachedUntil: null }])
            throw new Exception("Did not prefer fresh weekly API reading");
        AntigravityQuotaRules.ApplyQuotas(account, Google(), [Row(FiveHourWindow, 11), Row(WeeklyWindow, 55)], "", now);
        if (Card(account) is not [{ Used: 89, CachedUntil: null }, { Used: 45, CachedUntil: null }])
            throw new Exception("Recovery did not clear previous markers");
        AntigravityQuotaRules.ApplyQuotas(account, Google(), [Row(WeeklyWindow, 51)], "", now);
        if (Card(account) is not [{ Used: 49, CachedUntil: null }])
            throw new Exception("A verified weekly-only response must remove 5h");

        account = Saved();
        var disabled = Row(FiveHourWindow, 0);
        disabled.Disabled = true;
        var partial = Saved();
        if (!AntigravityQuotaRules.ApplyQuotas(partial, Google(), [disabled], "Pro", now) ||
            Card(partial) is not [{ Used: 29, CachedUntil: not null }, { Used: 16, CachedUntil: not null }])
            throw new Exception("A lone disabled 5h displaced usable periods");
        foreach (var api in new List<ModelQuotaInfo>[] { [], [new() { ModelId = "gemini", percentage = 0 }] })
        {
            var saved = Saved();
            try
            {
                AntigravityQuotaRules.ApplyQuotas(saved, api, [disabled], "Pro", now);
                throw new Exception("A disabled window bypassed the empty/stale data guard");
            }
            catch (InvalidOperationException) { }
            if (Card(saved) is not [{ Used: 29, CachedUntil: null }, { Used: 16, CachedUntil: null }])
                throw new Exception("A rejected snapshot modified saved periods");
        }
        AntigravityQuotaRules.ApplyQuotas(account, Google(), [disabled, Row(WeeklyWindow, 0)], "", now);
        if (Card(account) is not [{ Disabled: true, CachedUntil: null }, { Used: 100 }])
            throw new Exception("Verified disabled window hidden");
        AntigravityQuotaRules.ApplyQuotas(account, Google(), [], "", now);
        if (Card(account).Any(q => q.Disabled)) throw new Exception("Reused disabled window");
        account = Saved();
        AntigravityQuotaRules.ApplyQuotas(account, [Row(FiveHourWindow, 5, "gemini")], [], "", now);
        if (Card(account)[0] is not { Used: 95, CachedUntil: null }) throw new Exception("Masked fresh 5h");
        if (AntigravityQuotaRules.ApplyQuotas(Saved(), Google(), [], "Starter", now) ||
            AntigravityQuotaRules.ApplyQuotas(new(), Google(), [], "Pro", now))
            throw new Exception("Plan change or different account inherited a reading");

        var week = now.AddDays(3);
        var shortReset = now.AddHours(2);
        var live = Saved();
        live.quotas[1].RemainingFraction = 1;
        live.quotas[1].percentage = 100;
        AntigravityQuotaRules.ApplyQuotas(live, Google(), [], "Pro", now);
        var liveMeter = Meter(week.ToOffset(TimeSpan.FromHours(9)), .0949784);
        if (!AntigravityQuotaRules.ApplyQuotas(live, [liveMeter, Meter(week, 0, "agy-external")],
                [], "Pro", now.AddMinutes(1)) ||
            Card(live) is not [{ WindowDurationSeconds: FiveHourWindow, Used: 29, CachedUntil: not null },
                               { WindowDurationSeconds: WeeklyWindow, CachedUntil: null } weekly] ||
            Math.Abs(weekly.Used - 90.50216) > 1e-8 || weekly.ResetsAt != week ||
            Card(live)[0].CachedUntil != shortReset || liveMeter.WindowDurationSeconds != null)
            throw new Exception("Matching HTTP reset failed to update just the weekly CLI window");

        live.last_updated = now.AddMinutes(1).LocalDateTime;
        live = JsonSerializer.Deserialize<CloudAccount>(JsonSerializer.Serialize(live))!;
        if (AntigravityQuotaRules.ApplyQuotas(live,
                [Meter(week, .08), Meter(shortReset, 0), Meter(week, .12, "models/gemini-flash")], [], "Pro", now.AddMinutes(2)) ||
            Card(live) is not [{ Used: 100, CachedUntil: null }, { Used: 92, CachedUntil: null }])
            throw new Exception("Multiple windows, zero or persisted reset mapping failed");
        AntigravityQuotaRules.ApplyQuotas(live, [Meter(week, .01)], [Row(WeeklyWindow, 42)], "", now);
        if (Card(live) is not [{ Used: 58, CachedUntil: null }])
            throw new Exception("Inferred period overrode verified CLI on terminal exit");

        var collision = Saved();
        collision.quotas[1].ResetAt = shortReset;
        AntigravityQuotaRules.ApplyQuotas(collision, [Meter(shortReset, .01)], [], "Pro", now);
        if (Card(collision) is not [{ Used: 29, CachedUntil: not null }, { Used: 16, CachedUntil: not null }])
            throw new Exception("Ambiguous reset was assigned to two windows");
        var different = Saved();
        AntigravityQuotaRules.ApplyQuotas(different, [Meter(week.AddSeconds(1), .01),
            Meter(shortReset, .01, "models/claude"), Meter(week, double.NaN)], [], "Pro", now);
        if (Card(different) is not [{ Used: 29, CachedUntil: not null }, { Used: 16, CachedUntil: not null }])
            throw new Exception("Unrelated or invalid reading replaced a previous window");
        var changed = Saved();
        AntigravityQuotaRules.ApplyQuotas(changed, [Meter(week, .34)], [], "Ultra", now);
        if (Card(changed).Any(q => q.WindowDurationSeconds != null))
            throw new Exception("Plan change reused a previous period");
        Console.WriteLine("PASS exact Gemini reset match, partial cache, restart, collision, zero and CLI recovery");
        Console.WriteLine("PASS Windows agy loss, cache expiry, reload, weekly-only, disabled, plan change and recovery");
    }
}
