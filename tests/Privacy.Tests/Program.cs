using AIUsageMonitor.Services;
using AIUsageMonitor.Models;

static void Check(bool ok) { if (!ok) throw new Exception("Privacy check failed"); }
var path = AppDataPaths.PathForTest;
try
{
    var verifier = OAuthProof.CreateVerifier();
    Check(verifier.Length == 43 && verifier != OAuthProof.CreateVerifier());
    Check(OAuthProof.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk") ==
        "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM");
    const string endpoint = "https://hooks.slack.com/services/a/b/c";
    const string secret = "test-secret";
    Check(NotificationService.IsWebhook(endpoint));
    foreach (var invalid in new[] { "http://hooks.slack.com/services/a", "https://hooks.slack.com.example.org/services/a",
        "https://a" + "@hooks.slack.com/services/a", "https://hooks.slack.com:8443/services/a", "https://example.org" })
        Check(!NotificationService.IsWebhook(invalid));

    File.WriteAllText(path, $$"""{"SlackWebhookUrl":"{{endpoint}}","SlackBotToken":"{{secret}}","EnableSlackNotifications":true}""");
    var notifications = new NotificationService();
    var settings = notifications.Settings;
    await notifications.FlushAsync();
    var json = File.ReadAllText(path);
    Check(!json.Contains(endpoint) && !json.Contains(secret) && json.Contains("os2:"));
    settings.SlackStatus = "ready";
    settings.ScheduledStatus = "ready";
    Check(notifications.FlushAsync().IsCompleted);
    for (int i = 1; i <= 50; ++i) settings.RefreshIntervalMinutes = i;
    settings.MaxConcurrentRefreshes = 4;
    await notifications.FlushAsync();
    settings = new NotificationService().Settings;
    Check(settings.RefreshIntervalMinutes == 50 && settings.MaxConcurrentRefreshes == 4);
    Check(!File.ReadAllText(path).Contains(secret));
    Console.WriteLine("PASS display-only notifications, rapid changes and flush");
    Check(settings.SlackWebhookUrl == endpoint && settings.SlackBotToken == secret && settings.EnableSlackNotifications);
    int warnings = 0;
    notifications.SaveFailed += () => warnings++;
    File.Delete(path);
    Directory.CreateDirectory(path);
    notifications.Settings.RefreshIntervalMinutes = 22;
    Check(!await notifications.FlushAsync() && warnings == 1);
    Directory.Delete(path);
    Check(await notifications.FlushAsync() && new NotificationService().Settings.RefreshIntervalMinutes == 22);
    File.Delete(path);
    Directory.CreateDirectory(path);
    notifications.Settings.RefreshIntervalMinutes = 25;
    Check(!await notifications.FlushAsync() && warnings == 2);
    notifications.Settings.RefreshIntervalMinutes = 31;
    Check(!await notifications.FlushAsync() && warnings == 2);
    Directory.Delete(path);
    notifications.Settings.RefreshIntervalMinutes = 33;
    Check(await notifications.FlushAsync() && new NotificationService().Settings.RefreshIntervalMinutes == 33);
    Check(!File.ReadAllText(path).Contains(secret));
    Console.WriteLine("PASS failed flush, retry, latest edit wins, warning deduplication");
    await ResetReminderTests.Run();
    const string damaged = """{"SlackBotToken":"os2:?"}""";
    File.WriteAllText(path, damaged);
    var broken = new NotificationService();
    broken.Settings.LanguageCode = "ko";
    Check(!await broken.FlushAsync());
    Check(File.ReadAllText(path) == damaged);
    Console.WriteLine("PASS Slack host, migration, round trip, failed read preservation");
}
finally { if (Directory.Exists(path)) Directory.Delete(path); else File.Delete(path); }

namespace AIUsageMonitor.Services
{
    internal static class AppDataPaths
    {
        internal static readonly string PathForTest = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".json");
        internal static string GetDataFilePath(string name, string directory) => PathForTest;
    }
    internal static class FileSystem { internal static string AppDataDirectory => AppContext.BaseDirectory; }
    internal static class AppPalette { internal static Color Get(string key) => new(); }
}
public class Color;
namespace Microsoft.Maui.Storage
{
    internal class SecureStorage
    {
        private string? _saved;
        public static SecureStorage Default { get; } = new();
        public bool Remove(string key) { bool hadValue = _saved != null; _saved = null; return hadValue; }
        public Task<string?> GetAsync(string key) => Task.FromResult(_saved);
        public Task SetAsync(string key, string value) { _saved = value; return Task.CompletedTask; }
    }
}
