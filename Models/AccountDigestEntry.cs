namespace AIUsageMonitor.Models;

// Only anonymous account numbers may leave the app.
public sealed record AccountDigestEntry(
    string Provider, int AccountNumber, int UsagePercent, bool IsAvailable, long ResetAt)
{
    public string AccountName => $"Account {AccountNumber}";
    public string ResetTimeFormatted =>
        DateTimeOffset.FromUnixTimeSeconds(ResetAt).ToLocalTime().ToString("MM/dd HH:mm");
}
