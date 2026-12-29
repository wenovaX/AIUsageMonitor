using AIUsageMonitor.Services;

internal static class CliCreditTests
{
    internal const string Zero = """
        {"status":"SUCCESS","num_turns":0,"response":"Remaining credits: 99",
         "command":{"name":"credits","data":{"remaining_credits":0}}}
        """;

    internal static void Run()
    {
        Check(AntigravityCliStatus.ParseCredits(Zero) == 0, "A real zero was lost");
        Check(AntigravityCliStatus.ParseCredits(Zero.Replace("SUCCESS", "success")) == 0, "Lowercase status");
        Check(AntigravityCliStatus.ParseCredits(Zero.Replace("credits\":0", "credits\":17.5")) == 17.5,
            "Balance must come from command data");
        foreach (var bad in new[]
        {
            "{", "[]", """{"response":"Remaining credits: 42"}""",
            Zero.Replace("SUCCESS", "FAILURE"), Zero.Replace("\"SUCCESS\"", "true"),
            Zero.Replace("turns\":0", "turns\":1"), Zero.Replace("\"credits\"", "\"usage\""),
            Zero.Replace("remaining_credits", "unrelated"), Zero.Replace("credits\":0", "credits\":null"),
            Zero.Replace("credits\":0", "credits\":-1"), Zero.Replace("credits\":0", "credits\":1e999"),
            Zero.Replace("credits\":0", "credits\":1,\"remaining_credits\":0")
        })
            Check(AntigravityCliStatus.ParseCredits(bad) == null, "Untrusted credits accepted");
        foreach (var plan in new[] { "Google AI Pro", "Antigravity Pro Quota", "Google AI Ultra 5x" })
            Check(GoogleRadarService.NeedsCliCredits(plan, null) &&
                !GoogleRadarService.NeedsCliCredits(plan, 0) && !GoogleRadarService.NeedsCliCredits(plan, 12),
                "Google balance must take precedence, including zero");
        foreach (var plan in new[] { "Starter", "Free", "Enterprise", "unknown", null })
            Check(!GoogleRadarService.NeedsCliCredits(plan, null), "Unnecessary CLI credits request");
        Console.WriteLine("PASS credits command, zero, invalid response, tier eligibility and Google priority");
    }

    internal static async Task CheckProfileAsync(AntigravityProfiles profiles, string id, string email, string identity)
    {
        const string key = "TEST_AGY_CREDITS";
        var original = Environment.GetEnvironmentVariable(key);
        var marker = Path.Combine(Path.GetDirectoryName(identity)!, "credits-invoked");
        var checks = Path.Combine(Path.GetDirectoryName(identity)!, "status-checked");
        var batch = new Lazy<Task<string?>>(() => throw new Exception("Shared login used for a private profile"));
        try
        {
            foreach (var scenario in new[] { "old", "skip", "ok", "bad", "unavailable", "switch" })
            {
                File.Delete(marker);
                Environment.SetEnvironmentVariable(key, scenario);
                var result = await GoogleRadarService.ReadWindowsUsageOnWorkerAsync(id, email, default, batch,
                    profiles, requestCredits: () => Task.FromResult(scenario != "skip"));
                Check(File.Exists(marker) == (scenario is not ("old" or "skip")), "Unexpected credits invocation");
                Check(result.Credits == (scenario == "ok" ? 0d : (double?)null), "Unsafe credit result");
                Check(result.Quotas.Count == (scenario == "switch" ? 0 : 2), "Incorrect quota isolation");
                if (scenario != "switch") Check(result.NeedsRelink == false, "Optional balance invalidated login");
            }
            File.WriteAllText(identity, email);
            File.Delete(marker);
            Environment.SetEnvironmentVariable(key, "slow-status");
            var timing = new AntigravityTiming(1);
            var timedOut = await GoogleRadarService.ReadWindowsUsageOnWorkerAsync(id, email, default, batch,
                profiles, timing, () => Task.FromResult(true)).WaitAsync(TimeSpan.FromSeconds(12));
            Check(File.Exists(marker) && File.ReadAllText(checks) == ".." &&
                timedOut is { Credits: null, NeedsRelink: false } &&
                timedOut.Quotas.Count == 2 && timing.Credits == AgyOutcome.Timeout && timing.Cli == AgyOutcome.Ok,
                $"Slow identity checks lost quota (usage={timing.Cli}, credits={timing.Credits})");
            Console.WriteLine($"PASS two slow identity checks, stalled credits, {timedOut.Quotas.Count} quotas in {timing[AgyStage.Cli]}ms");
            Environment.SetEnvironmentVariable(key, "parallel");
            var parallel = await profiles.ReadOnWorkerAsync(id, email, default,
                requestCredits: async () => { await Task.Delay(800); return true; });
            Check(parallel is { Credits: 0, Quotas.Count: 2 }, "Normal parallel credits lost after usage completed");
            Environment.SetEnvironmentVariable(key, "suspended");
            File.Delete(marker);
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var reading = profiles.ReadOnWorkerAsync(id, email, cancel.Token, requestCredits: () => Task.FromResult(true));
            while (!File.Exists(marker) && !reading.IsCompleted && !cancel.IsCancellationRequested) await Task.Delay(20);
            cancel.Cancel();
            try { await reading; throw new Exception("Ignored parent cancellation"); }
            catch (OperationCanceledException) { }
            Check(File.Exists(marker) && File.ReadAllText(identity) == email, "Canceled credit read changed login");
            Console.WriteLine("PASS isolated credits, version gate, CLI errors, account switch, timeout and cancellation");
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, original);
            File.Delete(marker);
            File.Delete(checks);
            File.WriteAllText(identity, email);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
