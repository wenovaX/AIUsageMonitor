using System.Text.Json;
using AIUsageMonitor.Models;
using AIUsageMonitor.PlatformImplementations;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

const string login = "Signed in as test@example.com (Google OAuth).\n";
const string shortRow = "Gemini Models\tFive Hour Limit Remaining\t82%\t2026-12-21T06:00:00Z";
const string weekRow = "Gemini Models\tWeekly Limit Remaining\t0%\t2026-12-25T12:57:05Z";
static string Usage(params string[] rows) => JsonSerializer.Serialize(new { response = string.Join("\r\n", rows) });
static string? Env(string name) => Environment.GetEnvironmentVariable(name);

// Child processes stand in for agy, persisting identity only under the supplied HOME.
if (args.Length > 0)
{
    if (Env("AGY_CLI_DISABLE_AUTO_UPDATE") != "true" || Env("GEMINI_API_KEY") != null ||
        Env("GOOGLE_API_KEY") != null || Env("AGY_ADC_AUTH") != null)
        Environment.Exit(2);
    if (args is ["login", "--status"] && Env("TEST_AGY_PROBE") is { } fakeStatus)
    {
        if (fakeStatus == "signed-out")
        {
            Console.Error.WriteLine("Error: not signed in; run 'agy.exe login' to sign in");
            Environment.Exit(1);
        }
        if (fakeStatus == "unknown") { Console.WriteLine("Unexpected status format"); return; }
        if (fakeStatus == "network") { Console.Error.WriteLine("Error: login request timed out"); Environment.Exit(1); }
    }
    if (Env("TEST_AGY_SHARED") == "1")
    {
        if (args is not ["login", "--status"] || Env("HOME") != Env("TEST_AGY_PARENT") ||
            Env("AGY_CLI_FORCE_FILE_TOKEN_STORAGE") != "0" || Env("XDG_CONFIG_HOME") != Env("TEST_AGY_PARENT"))
            Environment.Exit(2);
        Console.Write(login);
        return;
    }
    var home = Directory.GetCurrentDirectory();
    var temp = Path.Combine(home, "tmp");
    if (OperatingSystem.IsWindows() && (Env("USERPROFILE") != home ||
        Env("HOMEDRIVE") + Env("HOMEPATH") != home ||
        Env("APPDATA") != Path.Combine(home, "AppData", "Roaming") ||
        Env("LOCALAPPDATA") != Path.Combine(home, "AppData", "Local") ||
        Env("XDG_STATE_HOME") != Path.Combine(home, ".local", "state") ||
        Env("GOOGLE_CLOUD_PROJECT") != null || Env("CLOUDSDK_CONFIG") != null ||
        Env("CODEX_HOME") != null || Env("AGY_HOME") != null || Env("AGY_CLI_HOME") != null))
        Environment.Exit(2);
    if (Directory.GetParent(home)?.Parent?.FullName != Env("TEST_AGY_PROFILES") || Env("HOME") != home ||
        Env("AGY_CLI_FORCE_FILE_TOKEN_STORAGE") != "1" || Env("GOOGLE_APPLICATION_CREDENTIALS") != null ||
        Env("TEMP") != temp || Env("TMP") != temp || Env("TMPDIR") != temp || !Directory.Exists(temp) ||
        Env("XDG_CONFIG_HOME") != Path.Combine(home, ".config") ||
        Env("XDG_DATA_HOME") != Path.Combine(home, ".local", "share") ||
        Env("XDG_CACHE_HOME") != Path.Combine(home, ".cache"))
        Environment.Exit(2);
    if (args is ["login", "--status"])
    {
        if (!File.Exists("identity")) Environment.Exit(1);
        if (Env("TEST_AGY_CREDITS") == "slow-status")
        {
            await Task.Delay(3200);
            File.AppendAllText("status-checked", ".");
        }
        Console.WriteLine($"Signed in as {File.ReadAllText("identity")} (Google OAuth).");
    }
    else if (args is ["login"])
    {
        if (Environment.GetEnvironmentVariable("TEST_AGY_NO_SAVE") != null) return;
        File.WriteAllText("identity", Environment.GetEnvironmentVariable("TEST_AGY_EMAIL"));
        if (OperatingSystem.IsWindows() && Env("TEST_AGY_SHARED_ONLY") == null)
        {
            var token = AntigravityProfiles.TerminalLogin(home);
            Directory.CreateDirectory(token.DirectoryName!);
            File.WriteAllText(token.FullName, "fixture");
        }
        if (Env("TEST_AGY_FIRST_LINK") is { } probe)
        {
            File.WriteAllText(Path.Combine(home, "..", "login-started"), "fixture");
            // Simulate another successful link while the browser is open.
            if (Guid.TryParseExact(probe, "N", out _))
                File.WriteAllText(Path.Combine(home, "..", "current"), probe);
        }
        if (Environment.GetEnvironmentVariable("TEST_AGY_LOGIN_ERROR") != null) Environment.Exit(1);
        if (Environment.GetEnvironmentVariable("TEST_AGY_WAIT") != null) await Task.Delay(30000);
    }
    else if (args is ["--version"])
    {
        Console.WriteLine(Env("TEST_AGY_CREDITS") == "old" ? "1.2.0" : "1.6.4");
    }
    else if (args is ["--no-server", "--print", "/credits", "--output-format", "json"])
    {
        if (Console.ReadLine() != null) Environment.Exit(2);
        File.WriteAllText("credits-invoked", "fixture");
        switch (Env("TEST_AGY_CREDITS"))
        {
            case "slow-status" or "suspended": await Task.Delay(30000); break;
            case "parallel": await Task.Delay(4500); break;
            case "unavailable": Console.Error.WriteLine("invalid_grant"); Environment.Exit(1); break;
            case "bad": Console.WriteLine("{"); return;
            case "switch": File.WriteAllText("identity", "other@example.com"); break;
        }
        Console.WriteLine(CliCreditTests.Zero);
    }
    else if (args is ["usage", "--json"])
    {
        if (Env("TEST_AGY_CREDITS") == "parallel") await Task.Delay(4300);
        if (Env("TEST_AGY_PROBE") == "expired") { Console.WriteLine("""{"error":"invalid_grant"}"""); return; }
        if (Env("TEST_AGY_PROBE") == "denied") { Console.WriteLine("""{"error":{"status":"UNAUTHENTICATED"}}"""); return; }
        if (Env("TEST_AGY_PROBE") == "malformed") { Console.WriteLine("""{"error":"""); return; }
        if (Env("TEST_AGY_PROBE") == "disabled-json")
        {
            Console.WriteLine("""{"status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"name":"Gemini","buckets":[{"window":"5h","disabled":true}]}]}}}""");
            return;
        }
        if (Env("TEST_AGY_PROBE") is "disabled-text" or "disabled-pair")
        {
            const string blocked = "Gemini Models\tFive Hour Limit Remaining\tdisabled\t";
            Console.WriteLine(Env("TEST_AGY_PROBE") == "disabled-pair" ? Usage(blocked, weekRow) : Usage(blocked));
            return;
        }
        if (Environment.GetEnvironmentVariable("TEST_AGY_USAGE_ERROR") != null) Environment.Exit(1);
        Console.WriteLine(File.ReadAllText("identity") == "test@example.com" ? Usage(shortRow, weekRow) : Usage(weekRow));
        if (Environment.GetEnvironmentVariable("TEST_AGY_SWITCH") != null)
            File.WriteAllText("identity", "other@example.com");
        if (Env("TEST_AGY_REPLACE") != null)
            File.WriteAllText(Path.Combine(home, "..", "current"), Guid.NewGuid().ToString("N"));
    }
    else Environment.Exit(2);
    return;
}

Check(AntigravityCliStatus.MatchesAccount(login, "TEST@example.com"), "OAuth identity");
Check(AntigravityCliStatus.SignedInEmail(login) == "test@example.com", "Discover identity from agy");
foreach (var invalid in new[] { login + login, login.Replace("test@example.com", "invalid"), login.Replace("Google OAuth", "API Key") })
    Check(AntigravityCliStatus.SignedInEmail(invalid) == null, "Reject ambiguous or non-OAuth identity");
Check(!AntigravityCliStatus.MatchesAccount(login, "other@example.com"), "Account isolation");
Check(!AntigravityCliStatus.MatchesAccount(null, "test@example.com"), "Signed out");

StructuredUsageTests.Run();
CliCreditTests.Run();
await GoogleRadarTests.RunAsync();
await GoogleMetadataTests.RunAsync();

var clock = DateTimeOffset.UtcNow;
var empty = new ProviderQuota("gemini", 100, 100, clock.AddHours(3),
    WindowDurationSeconds: QuotaWindows.FiveHourWindow);
Check(ProviderQuotaSummary.RemainingRefillFraction(empty, clock) == .6f, "5h refill");
foreach (var (seconds, label) in new[] { (1, "1m"), (2520, "42m"), (3599, "1h"), (7200, "2h"),
    (86399, "1d"), (345600, "4d"), (2592000, "30d") })
    Check(ProviderQuotaSummary.RefillLabel(empty with { WindowDurationSeconds = 2592000,
        ResetsAt = clock.AddSeconds(seconds) }, clock) == label, $"Refill readout {label}");
Check(ProviderQuotaSummary.RemainingRefillFraction(empty with { WindowDurationSeconds = QuotaWindows.WeeklyWindow,
    ResetsAt = clock.AddDays(3.5) }, clock) == .5f, "weekly refill");
var faint = new RefillMark(.4f, .089f, .5f, true, "5m", RefillCue.For(TimeSpan.FromMinutes(5)));
var strong = faint with { Strength = .8f };
Check(faint.Visible && !faint.HasTrail && !faint.Drift, "No invisible drift on low usage");
Check(!(faint with { Strength = .12f }).Drift && strong.Drift, "Trail threshold");
Check(!(strong with { Label = null }).Drift && !(strong with { Fraction = 0 }).Drift, "Missing or expired marks sleep");
Check(new[] { faint, strong }.Any(m => m.Drift) && !new[] { faint, default(RefillMark) }.Any(m => m.Drift),
    "Only visible moving trails require continuous updates");
Check(RefillCue.For(TimeSpan.FromDays(4)).KeyframeCue == RefillCue.For(TimeSpan.FromDays(4) - TimeSpan.FromSeconds(30)).KeyframeCue,
    "Stable keyframes across countdown ticks");
foreach (int threshold in new[] { 10, 60, 1440 })
    Check(RefillCue.For(TimeSpan.FromMinutes(threshold)).KeyframeCue.GlowRole !=
        RefillCue.For(TimeSpan.FromMinutes(threshold) + TimeSpan.FromSeconds(1)).KeyframeCue.GlowRole, "Preserve cue transitions");
var previousCue = RefillCue.For(TimeSpan.FromDays(30));
foreach (int minutes in new[] { 5760, 1441, 1440, 120, 61, 60, 42, 11, 10, 5, 1 })
{
    var cue = RefillCue.For(TimeSpan.FromMinutes(minutes));
    Check(cue.Light > previousCue.Light && cue.Light <= 1 && cue.Cycle < previousCue.Cycle &&
        cue.PeakOpacity > previousCue.PeakOpacity && cue.TailDelay > previousCue.TailDelay &&
        cue.HeadRadius > previousCue.HeadRadius && cue.FlareWidth > previousCue.FlareWidth,
        $"Reset cue increases at {minutes} minutes");
    Check((cue.GlowRole != previousCue.GlowRole) == (minutes is 1440 or 60 or 10), "Reset color boundary");
    Check(cue.Cycle - CardMotion.BurstEnd >= 6, "Rest between reset flashes");
    Check(CardMotion.Lap(CardMotion.BurstEnd - cue.TailDelay) == 1, "Tail clears before pause");
    previousCue = cue;
}
Check(RefillCue.For(null) == default && RefillCue.For(TimeSpan.Zero) == default, "No expired glow");
Check(CardMotion.Flash(0) == 0 && CardMotion.Flash(.1) == 1 && CardMotion.Flash(.32) < .31 &&
    CardMotion.Flash(CardMotion.BurstEnd) == 0 && CardMotion.Flash(5) == 0, "Single reset flash");
Check(CardMotion.Lap(0) == 0 && CardMotion.Lap(.4) > CardMotion.Lap(.4 - previousCue.TailDelay),
    "Comet completes one lap and clears its tail");
float previousStrength = 0;
foreach (int used in new[] { 10, 50, 80, 99, 100 })
{
    var partial = empty with { Used = used };
    float strength = ProviderQuotaSummary.RefillStrength(partial);
    Check(strength > previousStrength && strength <= 1, "Increasing refill strength");
    Check(ProviderQuotaSummary.RemainingRefillFraction(partial, clock) == .6f, "Position independent of usage");
    previousStrength = strength;
}
Check(previousStrength == 1 && ProviderQuotaSummary.RefillStrength(empty with { Used = 0 }) == 0, "Refill extremes");
foreach (var (duration, expected) in new[] { (QuotaWindows.FiveHourWindow, "5h"), (QuotaWindows.WeeklyWindow, "7d"), (2592000, "30d") })
{
    var full = empty with { Used = 0, WindowDurationSeconds = duration, ResetsAt = clock.AddSeconds(duration) };
    var start = RefillMark.For(full, clock);
    Check(start.Visible && start.Fraction == 1 && start.Label == expected && !start.HasGlow && !start.HasTrail,
        $"Full quota shows a plain {expected} countdown");
    var lastMinute = clock.AddSeconds(duration - 30);
    var plain = RefillMark.For(full, lastMinute);
    var active = RefillMark.For(full with { Used = 50 }, lastMinute);
    Check(plain.Visible && plain.Label == "1m" && plain.Pulse == null && !plain.HasGlow && !plain.HasTrail && !plain.Moving,
        "No effects even just before full quota resets");
    Check(active.Label == plain.Label && active.Fraction == plain.Fraction && active.HasGlow && active.Drift &&
        RefillMark.For(full, lastMinute) == plain, "Only effects change when usage changes");
    Check(!RefillMark.For(full, clock.AddSeconds(duration)).Visible, "Full quota countdown expires");
}
var mixedMarks = new[] { RefillMark.For(empty with { Used = 0 }, clock),
    RefillMark.For(empty with { WindowDurationSeconds = QuotaWindows.WeeklyWindow, ResetsAt = clock.AddDays(2) }, clock) };
Check(mixedMarks[0].Label == "3h" && !mixedMarks[0].HasGlow && mixedMarks[1].Label == "2d" &&
    mixedMarks[1].HasGlow && mixedMarks[1].HasTrail, "Independent effects for full 5h and depleted weekly quotas");
Console.WriteLine("PASS full and mixed quota countdowns");
foreach (var skip in new[] { empty with { Used = -1 }, empty with { Disabled = true }, empty with { Limit = 0 },
    empty with { ResetsAt = null }, empty with { ResetsAt = clock }, empty with { ResetsAt = clock.AddHours(6) },
    empty with { WindowDurationSeconds = null }, empty with { WindowDurationSeconds = 0 } })
    Check(ProviderQuotaSummary.RemainingRefillFraction(skip, clock) == 0 &&
        ProviderQuotaSummary.RefillLabel(skip, clock) == null && !RefillMark.For(skip, clock).Visible, "No misleading refill mark");
Check(ProviderQuotaSummary.RemainingRefillFraction(empty with { WindowDurationSeconds = 2592000,
    ResetsAt = clock.AddDays(6) }, clock) == .2f, "30-day refill");
var due = empty with { ResetsAt = clock, Used = 25 };
var later = empty with { ResetsAt = clock.AddHours(1) };
ProviderQuota[] windows = [later, due, empty with { ResetsAt = clock }, due with { Disabled = true, ResetsAt = clock.AddSeconds(-1) }];
Check(ProviderQuotaSummary.NextReset(windows, clock.AddMinutes(-1)) == clock, "First active reset");
Check(ProviderQuotaSummary.NextReset([due], clock.AddSeconds(-1)) == clock, "Reset with quota left");
Check(ProviderQuotaSummary.NextReset(windows, clock) == later.ResetsAt, "Coalesce simultaneous resets");
Check(ProviderQuotaSummary.NextReset([later, due with { ResetsAt = null }], clock.AddHours(1)) is null, "No repeated refresh");
Console.WriteLine("PASS automatic reset scheduling");
foreach (var (seconds, hours) in new[] { (18000, 1), (604800, 12), (28 * 86400, 24),
    (29 * 86400, 24), (30 * 86400, 24), (31 * 86400, 24) })
{
    var window = empty with { WindowDurationSeconds = seconds, ResetsAt = clock.AddHours(hours) };
    var reset = window.ResetsAt!.Value;
    Check(ProviderQuotaSummary.RefillPulseProgress(window, clock) == 0 &&
        ProviderQuotaSummary.RefillPulseProgress(window, clock.AddMinutes(30 * hours)) == .5f &&
        ProviderQuotaSummary.RefillPulseProgress(window, reset.AddMinutes(-5)) > .9f, "Increasing refill intensity");
    float fiveMinutes = ProviderQuotaSummary.RemainingRefillFraction(window, reset.AddMinutes(-5));
    Check(fiveMinutes == 300f / seconds, $"Five minutes remaining: {seconds}");
    Check(ProviderQuotaSummary.RemainingRefillFraction(window, reset.AddMinutes(-1)) < fiveMinutes &&
        ProviderQuotaSummary.RemainingRefillFraction(window, reset.AddSeconds(-1)) > 0 &&
        ProviderQuotaSummary.RemainingRefillFraction(window, reset) == 0, $"Countdown direction: {seconds}");
    Check(ProviderQuotaSummary.RefillPulseProgress(window, clock.AddSeconds(-1)) is null, $"Early pulse: {seconds}");
    Check(ProviderQuotaSummary.RefillPulseProgress(window, clock) is not null, $"Missing pulse at threshold: {seconds}");
    Check(ProviderQuotaSummary.RefillPulseProgress(window, clock.AddSeconds(1)) is not null, $"Missing pulse: {seconds}");
    Check(ProviderQuotaSummary.RefillPulseProgress(window, clock.AddHours(hours)) is null, "Pulse after reset");
    Check(ProviderQuotaSummary.RefillPulseProgress(window with { Used = 80 }, clock) == 0, "Partial quota pulse at threshold");
    Check(ProviderQuotaSummary.RefillPulseProgress(window with { Disabled = true }, clock) is null, "Disabled pulse");
}
Console.WriteLine("PASS refill pulse boundaries: 5h/1h, weekly/12h, monthly/24h");
Console.WriteLine("PASS 5h, weekly and 30-day refill progress, disabled, available, stale and unknown windows");

var both = AntigravityCliStatus.ParseUsage(Usage(weekRow, shortRow,
    "Non-Gemini Models\tWeekly Limit Remaining\t30%\t2026-12-26T01:00:00Z"));
Check(both.Count == 3, "Two families");
Check(both.All(AntigravityCliStatus.IsWindowQuota), "CLI windows visible");
Check(!AntigravityCliStatus.IsWindowQuota(new() { ModelId = "gemini-pro", percentage = 0 }),
    "A Google model without a reported period is not a CLI window");
Check(both.Single(q => q.ModelId == "agy-gemini" && q.WindowDurationSeconds == 18000).RemainingPercent == 82, "Five hours");
var weekly = both.Single(q => q.ModelId == "agy-gemini" && q.WindowDurationSeconds == 604800);
Check(weekly.RemainingPercent == 0 && weekly.ResetAt == new DateTimeOffset(2026,12,25,12,57,5,TimeSpan.Zero), "Weekly UTC reset");
var single = AntigravityCliStatus.ParseUsage(Usage(weekRow));
Check(single.Count == 1 && single[0].WindowDurationSeconds == 604800, "No inferred short limit");
var disabled = AntigravityCliStatus.ParseUsage(Usage(weekRow, "Gemini Models\tFive Hour Limit Remaining\tdisabled\t",
    "Claude and GPT models\tFive Hour Limit Remaining\tdisabled\t"));
var activeShort = both.Single(q => q.ModelId == "agy-gemini" && q.WindowDurationSeconds == 18000);
var blockedShort = disabled.Single(q => q.ModelId == "agy-gemini" && q.Disabled);
const string noBalance = "Gemini Models\tFive Hour Limit Remaining\tdisabled\t";
foreach (int balance in new[] { 82, 0 })
{
    var reported = shortRow.Replace("82%", $"{balance}%");
    foreach (var pair in new[] { Usage(reported, noBalance), Usage(noBalance, reported) })
    {
        var q = AntigravityCliStatus.ParseUsage(pair).Single();
        Check(!q.Disabled && q.RemainingPercent == balance && q.ResetAt == activeShort.ResetAt,
            "Disabled duplicate replaced a reported CLI balance");
    }
}
foreach (var pair in new[] { Usage(shortRow, shortRow.Replace("82%", "95%")),
                              Usage(shortRow.Replace("82%", "95%"), shortRow) })
    Check(AntigravityCliStatus.ParseUsage(pair).Single().RemainingPercent == 82, "Higher CLI duplicate won");
Console.WriteLine("PASS CLI duplicate order, disabled, zero and lower balance");
foreach (var pair in new[] { new[] { activeShort, blockedShort }, new[] { blockedShort, activeShort } })
{
    var mixed = new CloudAccount();
    mixed.UpdateQuotas(pair);
    Check(mixed.quotas.Single() is { Disabled: false, RemainingPercent: 82 }, "Active CLI row lost to disabled duplicate");
}
var stored = new CloudAccount();
Check(AntigravityQuotaRules.UsableWindows(disabled) is [{ Disabled: false }, { Disabled: true, ModelId: "agy-gemini" }],
    "Keep disabled 5h only with a matching active family");
var unlabelled = new ProviderQuota("Gemini", 92, 100, clock.AddHours(2));
var starter = ProviderQuotaSummary.SummarizeAntigravity([unlabelled, unlabelled with { Scope = "Claude" }], ProviderPlanTier.Free);
Check(starter is [{ WindowDurationSeconds: 604800, Used: 92 }, { WindowDurationSeconds: null }], "Starter fallback is Gemini only");
Check(ProviderQuotaSummary.SummarizeAntigravity([unlabelled, unlabelled with { WindowDurationSeconds = 18000 }], ProviderPlanTier.Free)
    is [{ WindowDurationSeconds: 18000 }], "Reported windows override plan defaults");
foreach (var tier in new[] { ProviderPlanTier.Pro, ProviderPlanTier.Ultra, ProviderPlanTier.Unknown })
    Check(ProviderQuotaSummary.SummarizeAntigravity([unlabelled], tier) is [{ WindowDurationSeconds: null }],
        "Missing paid windows are not inferred from time left");
var timed = unlabelled with { WindowDurationSeconds = 18000, RequiresCredits = true };
var combined = ProviderQuotaSummary.SummarizeAntigravity([
    unlabelled with { Scope = "Claude", RequiresCredits = false },
    timed with { WindowDurationSeconds = 604800 },
    timed with { Disabled = true, Limit = 0 },
    timed with { Used = 99, ModelId = "models/CHAT_internal" },
    timed with { Used = 99, Scope = "models/tab_hidden" },
    timed with { Used = 90, ResetsAt = clock },
    timed with { ResetsAt = null },
    timed,
    timed with { ResetsAt = clock.AddHours(1), RequiresCredits = false, ModelId = "gemini-pro", Label = "Pro" },
    unlabelled
]);
Check(combined is [
    { Scope: "gemini", WindowDurationSeconds: 18000, Used: 92, Disabled: false, ModelId: null, Label: null, RequiresCredits: null },
    { Scope: "gemini", WindowDurationSeconds: 604800, RequiresCredits: true },
    { Scope: "non_gemini", WindowDurationSeconds: null, RequiresCredits: false }
] && combined[0].ResetsAt == clock.AddHours(1),
    "Choose the lowest active balance then earliest reset, preserving family order and credit consensus");
stored.UpdateQuotas(disabled.Where(AntigravityCliStatus.IsWindowQuota));
var restored = JsonSerializer.Deserialize<CloudAccount>(JsonSerializer.Serialize(stored))!;
var details = ProviderQuotaSummary.SummarizeAntigravity(restored.quotas.Select(ProviderQuota.FromAntigravity));
var overview = ProviderQuotaSummary.OverviewQuotas(new(AiProvider.Antigravity, details));
Check(details.Count == 3 && overview is [{ WindowDurationSeconds: 18000, Disabled: true, Limit: 0, ResetsAt: null },
    { WindowDurationSeconds: 604800, Disabled: false, Used: 100, Limit: 100 }], "Disabled 5h and exhausted week after persistence");
Check(ProviderQuotaSummary.IsDisabledWithExhaustedWeek(overview[0], overview), "Disabled 5h with exhausted week");
Check(!ProviderQuotaSummary.IsDisabledWithExhaustedWeek(details.Single(q => q.Scope == "non_gemini"), details),
    "Do not use another model family's weekly quota");
Check(!ProviderQuotaSummary.IsDisabledWithExhaustedWeek(overview[0], [overview[1] with { Used = 99 }]) &&
      !ProviderQuotaSummary.IsDisabledWithExhaustedWeek(overview[0] with { Disabled = false }, overview) &&
      !ProviderQuotaSummary.IsDisabledWithExhaustedWeek(overview[0], [overview[1] with { Disabled = true }]),
    "Only disabled 5h and confirmed zero weekly remaining qualify");
stored.UpdateQuotas(single);
Check(ProviderQuotaSummary.OverviewQuotas(new(AiProvider.Antigravity,
    ProviderQuotaSummary.SummarizeAntigravity(stored.quotas.Select(ProviderQuota.FromAntigravity))))
    is [{ WindowDurationSeconds: 604800 }], "Do not invent missing 5h");
stored.UpdateQuotas(disabled);
stored.UpdateQuotas(both);
Check(stored.quotas.Any(q => q.WindowDurationSeconds == 18000 && !q.Disabled && q.RemainingPercent == 82), "Reactivated 5h");
Check(AntigravityCliStatus.ParseUsage(Usage("bad", shortRow.Replace("82%", "101%"), weekRow.Replace("Weekly", "Unknown"))).Count == 0, "Malformed rows");
var mixedRows = AntigravityCliStatus.ParseUsage(Usage(shortRow,
    "  Gemini Models \t Five Hour Limit Remaining \t 37% \t",
    shortRow + "\textra", weekRow + "\t", "Claude\tWeekly Limit Remaining\t42%",
    "Claude\tWeekly Limit Remaining\t\t", "Non-Gemini\tWeekly Limit Remaining\tDiSaBlEd\t"));
Check(mixedRows is [{ ModelId: "agy-gemini", percentage: 37, ResetAt: null },
    { ModelId: "agy-external", Disabled: true, ResetAt: null }],
    "Keep the last valid row per group and period, including a blank reset, and reject extra or missing fields");
var firstModel = new ModelQuotaInfo { display_name = "Gemini" };
var legacy = new CloudAccount { quotas = [firstModel, new() { display_name = "Gemini" }, new() { ModelId = "removed" }] };
legacy.UpdateQuotas([
    new() { ModelId = "Gemini", RemainingFraction = .401 },
    new() { ModelId = "Gemini", RemainingFraction = .4, RequiresCredits = true },
    new() { ModelId = "Gemini", percentage = 40, RequiresCredits = false },
    new() { ModelId = "Gemini", percentage = 90, WindowDurationSeconds = 18000 }
]);
Check(legacy.quotas is [{ RemainingFraction: .4, RequiresCredits: true }, { WindowDurationSeconds: 18000 }] &&
    ReferenceEquals(legacy.quotas[0], firstModel), "Reuse the first stored row and the first minimum balance per window");
var collection = legacy.quotas;
legacy.UpdateQuotas(collection.Reverse());
Check(ReferenceEquals(legacy.quotas, collection) && ReferenceEquals(collection[0], firstModel),
    "Refreshing existing windows must preserve the collection, row identities and order");
Console.WriteLine("PASS agy OAuth identity, isolation, Gemini 5h and weekly, weekly-only, external, disabled, malformed");

await CheckCliEnvironmentAsync();

static async Task ExpectReadFailureAsync(Func<Task> read, bool windowsAuth = false, bool missing = false)
{
    try { await read(); }
    catch (AgyAuthenticationException) when (windowsAuth && OperatingSystem.IsWindows()) { return; }
    catch (DirectoryNotFoundException) when (missing && (!windowsAuth || !OperatingSystem.IsWindows())) { return; }
    catch (InvalidOperationException ex) when (ex is not AgyAuthenticationException && !missing &&
        (!windowsAuth || !OperatingSystem.IsWindows())) { return; }
    throw new Exception("Expected a failed agy probe");
}

static async Task CheckFirstLinkAsync(AntigravityProfiles profiles, string root, string email, string other)
{
    var id = Guid.NewGuid();
    var directory = Path.Combine(root, "agy-profiles", id.ToString("N"));
    var marker = Path.Combine(directory, "current");
    var started = Path.Combine(directory, "login-started");
    Task Link(string expected, CancellationToken token = default) =>
        profiles.ConnectAsync(id.ToString(), expected, token, onlyIfUnlinked: true);

    Environment.SetEnvironmentVariable("TEST_AGY_FIRST_LINK", "watch");
    try { await Link(other); throw new Exception("First link accepted a different account"); }
    catch (InvalidDataException) { }
    Check(!profiles.HasPrivateProfile(id.ToString()), "Mismatched first login left a profile");
    File.Delete(started);
    Environment.SetEnvironmentVariable("TEST_AGY_WAIT", "1");
    using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
    {
        var pending = Link(email, cancel.Token);
        while (!File.Exists(started) && !pending.IsCompleted) await Task.Delay(10);
        cancel.Cancel();
        try { await pending; throw new Exception("Canceled first link succeeded"); }
        catch (OperationCanceledException) { }
    }
    Check(File.Exists(started) && !profiles.HasPrivateProfile(id.ToString()), "Canceled staged login persisted");
    Environment.SetEnvironmentVariable("TEST_AGY_WAIT", null);
    await Link(email);
    var generation = File.ReadAllText(marker);
    var home = Path.Combine(directory, generation);
    Check(profiles.IsLinked(id.ToString()) && File.ReadAllText(Path.Combine(home, "identity")) == email,
        "Matching first link was not activated");
    File.Delete(started);
    try { await Link(email); throw new Exception("First link replaced an active generation"); }
    catch (InvalidOperationException) { }
    Check(!File.Exists(started) && File.ReadAllText(marker) == generation, "Existing login initiated a browser sign-in");

    File.WriteAllText(marker, "damaged");
    try { await Link(email); throw new Exception("First link silently repaired a damaged marker"); }
    catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
    Check(File.ReadAllText(marker) == "damaged", "Damaged marker overwritten");
    File.Delete(marker);
    Environment.SetEnvironmentVariable("TEST_AGY_FIRST_LINK", generation);
    try { await Link(email); throw new Exception("First link replaced a concurrently activated profile"); }
    catch (InvalidOperationException) { }
    Check(File.ReadAllText(marker) == generation && Directory.GetDirectories(directory).Single() == home &&
        File.ReadAllText(Path.Combine(home, "identity")) == email, "Lost original login or leaked a staged generation");
    Environment.SetEnvironmentVariable("TEST_AGY_FIRST_LINK", null);
    profiles.Remove(id.ToString());
    Console.WriteLine("PASS agy first link, identity, cancellation, active, damaged and concurrent profile guards");
}

static async Task CheckCliEnvironmentAsync()
{
    var root = Path.Combine(AppContext.BaseDirectory, $"test &'$; {Guid.NewGuid():N}");
    var parentHome = Path.Combine(root, "parent");
    string[] auth = ["GEMINI_API_KEY", "GOOGLE_API_KEY", "AGY_ADC_AUTH", "GOOGLE_APPLICATION_CREDENTIALS"];
    if (OperatingSystem.IsWindows())
        auth = [.. auth, "GOOGLE_CLOUD_PROJECT", "CLOUDSDK_CONFIG", "CODEX_HOME", "AGY_HOME", "AGY_CLI_HOME"];
    string[] paths = ["HOME", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME"];
    string[] settings = ["AGY_CLI_DISABLE_AUTO_UPDATE", "AGY_CLI_FORCE_FILE_TOKEN_STORAGE"];
    string[] controls = ["TEST_AGY_PARENT", "TEST_AGY_PROFILES", "TEST_AGY_SHARED", "TEST_AGY_EMAIL", "TEST_AGY_SHARED_ONLY",
        "TEST_AGY_NO_SAVE", "TEST_AGY_LOGIN_ERROR", "TEST_AGY_USAGE_ERROR", "TEST_AGY_WAIT", "TEST_AGY_SWITCH", "TEST_AGY_REPLACE",
        "TEST_AGY_FIRST_LINK", "TEST_AGY_PROBE"];
    var inherited = auth.Concat(paths).Concat(settings).ToArray();
    var original = inherited.Concat(controls).ToDictionary(key => key, Env);
    var profiles = new AntigravityProfiles(root, Environment.ProcessPath);
    var a = Guid.NewGuid().ToString();
    var b = Guid.NewGuid().ToString();
    const string first = "test@example.com", second = "other@example.com";
    try
    {
        Directory.CreateDirectory(parentHome);
        foreach (var key in controls) Environment.SetEnvironmentVariable(key, null);
        foreach (var key in auth) Environment.SetEnvironmentVariable(key, "test-parent");
        foreach (var key in paths) Environment.SetEnvironmentVariable(key, parentHome);
        foreach (var key in settings) Environment.SetEnvironmentVariable(key, "0");
        Environment.SetEnvironmentVariable("TEST_AGY_PARENT", parentHome);
        Environment.SetEnvironmentVariable("TEST_AGY_PROFILES", Path.Combine(root, "agy-profiles"));
        var parent = inherited.Concat(["TEMP", "TMP", "TMPDIR"]).ToDictionary(key => key, Env);
        var workingDirectory = Directory.GetCurrentDirectory();
        void CheckParent() => Check(Directory.GetCurrentDirectory() == workingDirectory &&
            parent.All(pair => Env(pair.Key) == pair.Value) && !Directory.EnumerateFileSystemEntries(parentHome).Any(),
            "agy modified the parent environment or inherited home");

        Environment.SetEnvironmentVariable("TEST_AGY_SHARED", "1");
        var windows = new WindowsCliPlatform();
        var unix = new UnixCliPlatform();
        Check(windows.AllowsSharedAgyLogin && !unix.AllowsSharedAgyLogin, "Shared agy must be Windows-only");
        var shared = CliProcess.Antigravity(windows, Environment.ProcessPath!, null, AgyCommand.Status);
        using (var process = System.Diagnostics.Process.Start(shared)!)
        {
            var status = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Check(process.ExitCode == 0 && AntigravityCliStatus.MatchesAccount(status, first), "Windows shared login");
        }
        if (OperatingSystem.IsWindows())
        {
            Environment.SetEnvironmentVariable("TEST_AGY_PROBE", "signed-out");
            Check((await AntigravityCliStatus.ReadVerifiedUsageAsync(Environment.ProcessPath!, null, first, default)).Quotas.Count == 0,
                "Shared status implicated a private login");
            Environment.SetEnvironmentVariable("TEST_AGY_PROBE", null);
        }
        foreach (var command in new[] { AgyCommand.Login, AgyCommand.Status, AgyCommand.Usage, AgyCommand.Credits })
        {
            try
            {
                CliProcess.Antigravity(unix, Environment.ProcessPath!, null, command);
                throw new Exception($"Shared {command} accepted without a profile");
            }
            catch (ArgumentNullException) { }
        }
        Check(CliProcess.Antigravity(unix, Environment.ProcessPath!, null, AgyCommand.Version)
            .ArgumentList is ["--version"], "Mac version probe still allowed");
        CheckParent();
        Console.WriteLine("PASS Windows shared agy login, Mac shared rejection and version probe");
        if (!OperatingSystem.IsWindows())
        {
            Check(await AntigravityCliStatus.ReadLoginStatusAsync() == null, "Shared batch status on Mac");
            Check((await AntigravityCliStatus.ReadUsageAsync(first, default, Task.FromResult<string?>(login))).Quotas.Count == 0,
                "Shared usage accepted despite matching email on Mac");
        }
        try { await profiles.ReadAsync(a, first, default); throw new Exception("Unlinked account used shared login"); }
        catch (DirectoryNotFoundException) { }
        Check(!profiles.IsLinked(a) && !profiles.HasPrivateProfile(a), "Read created a missing profile");
        Environment.SetEnvironmentVariable("TEST_AGY_SHARED", null);
        if (!OperatingSystem.IsWindows())
        {
            var linkedHome = Directory.CreateDirectory(Path.Combine(root, "linked-temp")).FullName;
            var linkedTemp = Directory.CreateSymbolicLink(Path.Combine(linkedHome, "tmp"), parentHome);
            try
            {
                CliProcess.Antigravity(unix, Environment.ProcessPath!, linkedHome, AgyCommand.Status);
                throw new Exception("Redirected CLI temporary directory accepted");
            }
            catch (IOException) { }
            finally { linkedTemp.Delete(); }
        }
        CheckParent();
        Environment.SetEnvironmentVariable("TEST_AGY_EMAIL", first);
        await CheckFirstLinkAsync(profiles, root, first, second);
        Environment.SetEnvironmentVariable("TEST_AGY_NO_SAVE", "1");
        try { await profiles.ConnectAsync(a, first, default); throw new Exception("Unverified login accepted"); }
        catch (UnauthorizedAccessException) { }
        Check(!profiles.IsLinked(a), "No saved credentials");
        Environment.SetEnvironmentVariable("TEST_AGY_NO_SAVE", null);
        if (OperatingSystem.IsWindows())
        {
            Environment.SetEnvironmentVariable("TEST_AGY_SHARED_ONLY", "1");
            try { await profiles.ConnectAsync(a, first, default); throw new Exception("Accepted shared-only sign-in"); }
            catch (UnauthorizedAccessException) { }
            Check(!profiles.IsLinked(a) && !profiles.HasPrivateProfile(a), "An unverified local file was committed");
            Environment.SetEnvironmentVariable("TEST_AGY_SHARED_ONLY", null);
        }
        Environment.SetEnvironmentVariable("TEST_AGY_LOGIN_ERROR", "1");
        Environment.SetEnvironmentVariable("TEST_AGY_USAGE_ERROR", "1");
        var enrolled = await profiles.EnrollAsync(_ => null, default);
        Check(enrolled.Email == first, "Verified account identity");
        a = enrolled.Id;
        try { await profiles.ReadAsync(a, first, default); throw new Exception("Missing usage accepted"); }
        catch (InvalidOperationException) { }
        profiles = new AntigravityProfiles(root, Environment.ProcessPath);
        Check(profiles.IsLinked(a), "First quota failure erased a verified login");
        Environment.SetEnvironmentVariable("TEST_AGY_LOGIN_ERROR", null);
        Environment.SetEnvironmentVariable("TEST_AGY_USAGE_ERROR", null);
        Check((await profiles.ReadAsync(a, first, default)).Count == 2, "Retry without another login");
        Console.WriteLine("PASS agy verified login survives nonzero exit, initial usage outage and restart");
        var duplicate = await profiles.EnrollAsync(email => email == first ? a : null, default);
        Check(duplicate.Id == a && (await profiles.ReadAsync(a, first, default)).Count == 2, "Reuse matching account");
        Environment.SetEnvironmentVariable("TEST_AGY_EMAIL", "invalid");
        try { await profiles.EnrollAsync(_ => a, default); throw new Exception("Invalid account persisted"); }
        catch (InvalidDataException) { }
        Check((await profiles.ReadAsync(a, first, default)).Count == 2, "Invalid enrollment replaced a verified profile");
        Check(Directory.GetFiles(root, "current", SearchOption.AllDirectories).Length == 1, "Orphan sign-in");
        Console.WriteLine("PASS agy single sign-in, duplicate enrollment and invalid identity rollback");
        Environment.SetEnvironmentVariable("TEST_AGY_EMAIL", second);
        await profiles.ConnectAsync(b, second, default);
        try { await profiles.ConnectAsync(a, first, default); throw new Exception("Accepted wrong account"); }
        catch (InvalidDataException) { }
        Environment.SetEnvironmentVariable("TEST_AGY_WAIT", "1");
        using var cancel = new CancellationTokenSource(500);
        try { await profiles.ConnectAsync(b, second, cancel.Token); throw new Exception("Ignored cancellation"); }
        catch (OperationCanceledException) { }
        using var timeout = new CancellationTokenSource(10000);
        await profiles.ConnectAsync(b, second, timeout.Token);
        Check(profiles.IsLinked(b), "Login stuck after saving credentials");
        Environment.SetEnvironmentVariable("TEST_AGY_WAIT", null);
        await profiles.ConnectAsync(b, second, default);
        Check(Directory.GetFiles(root, "identity", SearchOption.AllDirectories).Length == 2, "Discarded profiles");
        profiles = new AntigravityProfiles(root, Environment.ProcessPath);
        var results = await Task.WhenAll(profiles.ReadAsync(a, first, default), profiles.ReadAsync(b, second, default));
        Check(results[0].Count == 2 && results[1].Count == 1, "Separate quotas after restart");
        var marker = Path.Combine(root, "agy-profiles", Guid.Parse(a).ToString("N"), "current");
        var generation = File.ReadAllText(marker);
        var identity = Path.Combine(Path.GetDirectoryName(marker)!, generation, "identity");
        Task Read() => profiles.ReadAsync(a, first, default);
        foreach (var probe in new[] { "disabled-text", "disabled-json" })
        {
            Environment.SetEnvironmentVariable("TEST_AGY_PROBE", probe);
            await ExpectReadFailureAsync(Read);
            Check(profiles.IsLinked(a) && File.ReadAllText(marker) == generation, "Missing balance invalidated the login");
        }
        Environment.SetEnvironmentVariable("TEST_AGY_PROBE", "disabled-pair");
        Check(await profiles.ReadAsync(a, first, default) is
            [{ Disabled: true, WindowDurationSeconds: 18000 }, { Disabled: false, WindowDurationSeconds: 604800, RemainingPercent: 0 }],
            "Disabled short window lost a valid weekly zero");
        Environment.SetEnvironmentVariable("TEST_AGY_PROBE", null);
        Console.WriteLine("PASS agy reconnect rejects lone disabled Gemini, keeps login and accepts verified weekly zero");
        var forbiddenShared = new Lazy<Task<string?>>(() => throw new Exception("Private profile used shared login"));
        await CliCreditTests.CheckProfileAsync(profiles, a, first, identity);
        Task<(IReadOnlyList<ModelQuotaInfo> Quotas, bool? NeedsRelink, double? Credits, bool? Linked)> Route(AntigravityTiming? timing = null) =>
            Task.Run(() => GoogleRadarService.ReadWindowsUsageOnWorkerAsync(a, first, default, forbiddenShared, profiles, timing));
        var verifiedTiming = new AntigravityTiming(1);
        var verified = await Route(verifiedTiming);
        Check(verified.Linked == true && verified.Quotas.Count == 2 && verified.NeedsRelink == false && verifiedTiming.Cli == AgyOutcome.Ok,
            "Verified private quota routing");
        foreach (var probe in new[] { "signed-out", "expired", "denied", "network", "unknown", "malformed" })
        {
            Environment.SetEnvironmentVariable("TEST_AGY_PROBE", probe);
            await ExpectReadFailureAsync(Read, windowsAuth: probe is "signed-out" or "expired" or "denied");
            if (OperatingSystem.IsWindows())
            {
                var failedTiming = new AntigravityTiming(1);
                var failed = await Route(failedTiming);
                var expected = probe switch
                {
                    "network" => AgyOutcome.Failed,
                    "malformed" or "unknown" => AgyOutcome.Invalid,
                    _ => AgyOutcome.AuthRequired
                };
                Check(failed.Quotas.Count == 0 && failedTiming.Cli == expected, $"Wrong CLI outcome for {probe}");
            }
        }
        Environment.SetEnvironmentVariable("TEST_AGY_PROBE", null);
        if (OperatingSystem.IsWindows())
        {
            var authFile = AntigravityProfiles.TerminalLogin(Path.GetDirectoryName(identity)!).FullName;
            File.Delete(authFile);
            await ExpectReadFailureAsync(Read, windowsAuth: true);
            Check((await Route()).NeedsRelink == true, "Missing private login did not request repair");
            File.WriteAllText(authFile, "");
            await ExpectReadFailureAsync(Read, windowsAuth: true);
            File.WriteAllText(authFile, "fixture");
        }
        Console.WriteLine("PASS private agy authentication vs shared, transport, unknown and malformed responses");
        File.Delete(identity);
        await ExpectReadFailureAsync(Read);
        File.WriteAllText(identity, second);
        await ExpectReadFailureAsync(Read, windowsAuth: true);
        File.WriteAllText(identity, first);
        Environment.SetEnvironmentVariable("TEST_AGY_REPLACE", "1");
        Environment.SetEnvironmentVariable("TEST_AGY_SWITCH", "1");
        await ExpectReadFailureAsync(Read);
        Environment.SetEnvironmentVariable("TEST_AGY_SWITCH", null);
        File.WriteAllText(identity, first);
        Environment.SetEnvironmentVariable("TEST_AGY_REPLACE", null);
        Check(File.ReadAllText(marker) != generation, "Fixture must switch the active profile");
        await ExpectReadFailureAsync(Read, windowsAuth: true, missing: true);
        File.Delete(marker);
        Check(profiles.HasPrivateProfile(a), "Lost private profile policy on missing marker");
        await ExpectReadFailureAsync(Read, windowsAuth: true, missing: true);
        Check((await Route()).Quotas.Count == 0, "Missing marker accepted a different login");
        foreach (var damaged in new[] { "", new string('x', 32), Guid.Empty.ToString("N") })
        {
            File.WriteAllText(marker, damaged);
            Check(!profiles.IsLinked(a) && profiles.HasPrivateProfile(a) && profiles.IsLinked(b),
                "Damaged marker affected another profile or allowed a shared login");
            await ExpectReadFailureAsync(Read, windowsAuth: true, missing: true);
            Check(File.ReadAllText(identity) == first, "Damaged marker removed an earlier login");
        }
        File.WriteAllText(marker, generation);
        Check((await profiles.ReadAsync(a, first, default)).Count == 2 &&
            (await profiles.ReadAsync(b, second, default)).Count == 1, "Independent profiles after recovery");
        File.WriteAllText(marker, "");
        try { await profiles.ConnectAsync(a, first, default); throw new Exception("Linked the wrong identity during repair"); }
        catch (InvalidDataException) { }
        Check(File.ReadAllText(identity) == first && !profiles.IsLinked(a), "Failed repair replaced the prior login");
        Environment.SetEnvironmentVariable("TEST_AGY_EMAIL", first);
        await profiles.ConnectAsync(a, first, default);
        Check(File.ReadAllText(identity) == first && File.ReadAllText(marker) != generation &&
            (await profiles.ReadAsync(a, first, default)).Count == 2 && (await profiles.ReadAsync(b, second, default)).Count == 1,
            "Verified repair reused or erased the old generation or replaced another account");
        Console.WriteLine("PASS agy missing, mismatched, replaced profiles and isolated recovery");
        Environment.SetEnvironmentVariable("TEST_AGY_SWITCH", "1");
        await ExpectReadFailureAsync(Read, windowsAuth: true);
        profiles.Remove(a);
        Check(!profiles.IsLinked(a) && profiles.IsLinked(b), "Selective removal");
        CheckParent();
        Console.WriteLine("PASS agy profiles, concurrent reads, relink rollback, cancellation, identity switch, deletion");
    }
    finally
    {
        foreach (var (key, value) in original) Environment.SetEnvironmentVariable(key, value);
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}


namespace AIUsageMonitor.Services
{
    internal record ProviderAccount(AiProvider Provider, IReadOnlyList<ProviderQuota> Quotas);
}
