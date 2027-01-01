using System.Globalization;
using System.Text.Json;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;
using static AIUsageMonitor.Services.CodexApiService;

internal static class CodexCreditTests
{
    internal static void Run()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            foreach (var locale in new[] { "de-DE", "fr-FR", "ko-KR", "en-US" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(locale);
                foreach (string json in new[] { "\"12.50\"", "12.50", "\"1.25e1\"" })
                {
                    using var value = JsonDocument.Parse(json);
                    if (new CreditDetails { Balance = value.RootElement }.GetBalance() != 12.5)
                        throw new Exception($"Incorrect API credit value in {locale}");
                }

                var row = new CodexAccount();
                CodexUsageService.ApplyUsage(row, new() { Credits = new() { Balance = JsonSerializer.SerializeToElement("0") } });
                if (row.CreditsStale || row.credits != 0 || row.CreditsCheckedAt == null)
                    throw new Exception("Explicit string zero was treated as missing");
                row.credits = 12.5;
                var checkedAt = row.CreditsCheckedAt;
                foreach (string json in new[] { "\"12,50\"", "\"1,234.56\"", "\"NaN\"", "\"Infinity\"",
                             "\"-Infinity\"", "\"1e999\"", "1e999", "-1e999", "null", "false" })
                {
                    using var value = JsonDocument.Parse(json);
                    CodexUsageService.ApplyUsage(row, new() { Credits = new() { Balance = value.RootElement } });
                    if (!row.CreditsStale || row.credits != 12.5 || row.CreditsCheckedAt != checkedAt)
                        throw new Exception($"Invalid credits replaced the last good reading in {locale}");
                }
                _ = JsonFileUtility.Serialize(new List<CodexAccount> { row });
            }
        }
        finally { CultureInfo.CurrentCulture = previous; }
        Console.WriteLine("PASS invariant Codex credits, finite values, zero and stale cache across four cultures");
    }
}
