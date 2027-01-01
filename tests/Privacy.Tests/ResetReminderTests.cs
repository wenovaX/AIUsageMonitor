using System.Text.Json;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;

internal static class ResetReminderTests
{
    internal static async Task Run()
    {
        var transport = new FakeSlack();
        var service = new NotificationService(transport);
        var settings = service.Settings;
        settings.SlackBotToken = "synthetic";
        settings.SlackChannelId = "test";
        long future = DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds();
        List<AccountDigestEntry> entries =
        [
            new("Antigravity", 2, 100, false, future),
            new("Codex", 1, 50, true, future),
            new("Codex", 2, 100, false, 0),
            new("Codex", 3, 100, false, future - 3 * 86400)
        ];
        settings.EnableScheduledAlerts = false;
        await service.ScheduleResetAlertsAsync(entries);
        if (transport.Requests.Count != 0) throw new Exception("Scheduled alerts are disabled");
        settings.EnableScheduledAlerts = true;
        LocalizationManager.Initialize("en");
        transport.Success = false;
        await service.ScheduleResetAlertsAsync(entries);
        transport.Success = true;
        await service.ScheduleResetAlertsAsync(entries);
        await service.ScheduleResetAlertsAsync(entries);
        if (transport.Requests.Count != 2 ||
            transport.Requests.Any(r => r.At != future || !r.Text.Contains("Antigravity") ||
                !r.Text.Contains("Account 2") || r.Text.Contains("now reset and available") ||
                !r.Text.Contains("refresh", StringComparison.OrdinalIgnoreCase)))
            throw new Exception("Wrong Slack reservation, wording, retry or deduplication");
        LocalizationManager.Initialize("ko");
        await service.ScheduleResetAlertsAsync([new("Codex", 1, 100, false, future)]);
        if (transport.Requests.Count != 3 || !transport.Requests[^1].Text.Contains("새로고침"))
            throw new Exception("Missing Korean reset reminder");
        await service.FlushAsync();
        Console.WriteLine("PASS offline Slack reminder timing, opt-out, retry, deduplication and wording");
    }

    private sealed class FakeSlack : HttpMessageHandler
    {
        internal List<(long At, string Text)> Requests { get; } = [];
        internal bool Success { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Requests.Add((payload.RootElement.GetProperty("post_at").GetInt64(),
                payload.RootElement.GetProperty("text").GetString()!));
            return new HttpResponseMessage { Content = new StringContent(Success ? """{"ok":true}""" : """{"ok":false}""") };
        }
    }
}
