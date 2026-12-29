#if MAC_PERSONAL
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using Foundation;
using System.Globalization;

namespace AIUsageMonitor;

public partial class MainPage
{
    private async Task<int?> PickAgentAccountAsync(AgentChoice[] accounts, bool quick, bool anonymous)
    {
        if (_menuLibrary == IntPtr.Zero) throw new InvalidOperationException();
        var now = DateTimeOffset.Now;
        var rows = accounts.Select(a => PickerRow(a, anonymous, now)).ToArray();
        var options = new Dictionary<string, string>
        {
            ["title"] = LocalizationManager.Text("picker.title"),
            ["context"] = quick ? LocalizationManager.Text("projects.quick") : LocalizationManager.Text("projects.run"),
            ["search"] = anonymous ? LocalizationManager.Text("picker.anonymous") : LocalizationManager.Text("picker.search"),
            ["all"] = LocalizationManager.Text("workspace.filter_all"),
            ["empty"] = LocalizationManager.Text("workspace.no_results"),
            ["clear"] = LocalizationManager.Text("picker.clear"),
            ["cancel"] = LocalizationManager.Text("common.cancel"),
            ["light"] = AppPalette.IsLight ? "1" : "0",
            ["rows"] = JsonFileUtility.Serialize(rows)
        };
        AddSheetPalette(options);
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var center = NSNotificationCenter.DefaultCenter;
        using var response = new NSString("AIUsage.AccountChosen");
        using var observer = center.AddObserver(response, note => result.TrySetResult(note.Object?.ToString()));
        try
        {
            using var request = new NSString("AIUsage.PickAccount");
            using var json = new NSString(JsonFileUtility.Serialize(options));
            center.PostNotificationName(request, json);
            return int.TryParse(await result.Task, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                && (uint)index < rows.Length && !rows[index].Busy ? index : null;
        }
        finally { center.RemoveObserver(observer); }
    }

    private static void AddSheetPalette(Dictionary<string, string> options)
    {
        foreach (string role in new[] { "Canvas", "Surface", "Outline", "TextPrimary", "TextSecondary",
            "TextMuted", "AgentLaunchText", "Warning", "GaugeTrack", "CodexDrawer", "CodexAccent", "CodexSecondary",
            "CodexLaunchStart", "CodexLaunchEnd", "CodexLaunchSpark", "AntigravityDrawer", "AntigravityAccent",
            "AntigravitySecondary", "AgyLaunchStart", "AgyLaunchEnd", "AgyLaunchSpark" })
            options[role] = AppPalette.Get(role).ToArgbHex();
    }
}
#endif
