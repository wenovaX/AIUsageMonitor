using AIUsageMonitor.Services;

internal static class StructuredUsageTests
{
    internal static void Run()
    {
        const string usage = """
            {
              "status":"SUCCESS",
              "command":{"name":"usage","data":{"groups":[
                {"name":"Gemini Models","buckets":[
                  {"window":"weekly","remaining_fraction":0,"reset_time":"2026-12-25T12:57:05Z"},
                  {"window":"5h","remaining_fraction":0.0025,"reset_time":"2026-12-24T01:02:03+09:00"}
                ]},
                {"name":"Claude and GPT models","buckets":[
                  {"window":"weekly","remaining_fraction":1},
                  {"window":"5h","disabled":true}
                ]}
              ]}},
              "response":"Gemini Models\tFive Hour Limit Remaining\t0%\t\nGemini Models\tWeekly Limit Remaining\t37%\t"
            }
            """;
        var rows = AntigravityCliStatus.ParseUsage(usage);
        Check(rows.Count == 4 && rows.All(AntigravityCliStatus.IsWindowQuota), "Two CLI families, two windows each");
        Check(rows[0] is { ModelId: "agy-gemini", WindowDurationSeconds: 604800, RemainingFraction: 0, Disabled: false }
            && rows[0].ResetAt == new DateTimeOffset(2026, 12, 25, 12, 57, 5, TimeSpan.Zero), "Confirmed structured zero");
        Check(rows[1] is { WindowDurationSeconds: 18000, RemainingPercent: 0.25, Disabled: false }
            && rows[1].ResetAt == new DateTimeOffset(2026, 12, 23, 16, 2, 3, TimeSpan.Zero), "Sub-percent and offset");
        Check(rows[2] is { ModelId: "agy-external", RemainingPercent: 100, ResetAt: null } &&
            rows[3] is { ModelId: "agy-external", Disabled: true, RemainingFraction: null }, "External windows");

        const string partial = """
            {
              "command":{"name":"usage","data":{"groups":[
                null, {"buckets":[]}, {"name":"Gemini Models","buckets":{}},
                {"name":"Gemini Models","buckets":[
                  false, {"window":"5h","remaining_fraction":null}, {"window":"5h"},
                  {"window":"5h","remaining_fraction":"0.7"}, {"window":"5h","remaining_fraction":-1},
                  {"window":"5h","remaining_fraction":1.01}, {"window":"monthly","remaining_fraction":1},
                  {"window":"weekly","remaining_fraction":0.625,"reset_time":123}
                ]}
              ]}},
              "response":"Gemini Models\tWeekly Limit Remaining\t12%\t\nGemini Models\tFive Hour Limit Remaining\tdisabled\t\nNon-Gemini\tWeekly Limit Remaining\t24%\t"
            }
            """;
        rows = AntigravityCliStatus.ParseUsage(partial);
        Check(rows is [
            { RemainingFraction: 0.625, ResetAt: null },
            { WindowDurationSeconds: 18000, Disabled: true },
            { ModelId: "agy-external", RemainingPercent: 24 }
        ], "Malformed buckets fall back to text independently of other windows");

        const string zero = """{"window":"weekly","remaining_fraction":0}""";
        const string disabled = """{"window":"weekly","disabled":true}""";
        const string higher = """{"window":"weekly","remaining_fraction":0.45}""";
        foreach (var items in new[] { new[] { zero, disabled, higher }, new[] { higher, disabled, zero } })
        {
            var json = """{"command":{"name":"usage","data":{"groups":[{"name":"Gemini","buckets":["""
                + string.Join(",", items) + "]}]}}}";
            Check(AntigravityCliStatus.ParseUsage(json) is [{ RemainingFraction: 0, Disabled: false }],
                "Duplicate structured rows must prefer a reported zero over a disabled or higher balance");
        }
        Check(AntigravityCliStatus.ParseUsage(usage.Replace("SUCCESS", "success")).Count == 4 &&
            AntigravityCliStatus.ParseUsage(usage.Replace("SUCCESS", "ERROR")).Count == 0 &&
            AntigravityCliStatus.ParseUsage(usage.Replace("\"usage\"", "\"credits\"")).Count == 0,
            "Reject errors or another command even if the response contains quota-like text");
        Console.WriteLine("PASS structured agy buckets, precise fractions, partial fallback, disabled and duplicate windows");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
