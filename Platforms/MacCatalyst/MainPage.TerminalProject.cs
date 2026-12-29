#if MACCATALYST && MAC_PERSONAL
using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using Foundation;

namespace AIUsageMonitor;

public partial class MainPage
{
    private async Task<string[][]?> ChooseAgentProjectAsync(TerminalTarget? target, string display, string[][] recent,
        string mode, Project? edit = null, int recentCount = 0)
    {
        if (_menuLibrary == IntPtr.Zero) throw new InvalidOperationException();
        var codex = target?.Provider != AiProvider.Antigravity;
        var options = new Dictionary<string, string>
        {
            ["caption"] = LocalizationManager.Text("workspace.terminal"),
            ["mode"] = mode,
            ["anonymous"] = IsAnonymousMode ? "1" : "0",
            ["recentCount"] = recentCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["saved"] = LocalizationManager.Text("projects.nav"),
            ["title"] = target == null ? LocalizationManager.Text(edit == null ? "agent.add" : "projects.edit") :
                LocalizationManager.Format("agent.title", target.Provider.Label()),
            ["description"] = edit?.Description ?? "",
            ["badge"] = (edit?.Badge ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["run"] = LocalizationManager.Text(codex ? "workspace.launch_codex" : "workspace.launch_agy"),
            ["primary"] = LocalizationManager.Text(codex ? "workspace.codex_project" : "workspace.agy_project"),
            ["pick"] = LocalizationManager.Text("workspace.choose_project"),
            ["cancel"] = LocalizationManager.Text("common.cancel"),
            ["account"] = target == null || IsAnonymousMode || display == target.Email ? display : $"{display}  ·  {target.Email}",
            ["codex"] = codex ? "1" : "0",
            ["light"] = AppPalette.IsLight ? "1" : "0",
            ["recent"] = JsonFileUtility.Serialize(recent),
            ["limit"] = TerminalProjects.MaxFolders.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["tooMany"] = LocalizationManager.Format("agent.limit", TerminalProjects.MaxFolders),
            ["projects"] = LocalizationManager.Text("agent.projects"),
            ["folders"] = LocalizationManager.Text("agent.folders"),
            ["add"] = LocalizationManager.Text("agent.add"),
            ["extra"] = LocalizationManager.Text("agent.extra"),
            ["remove"] = LocalizationManager.Text("agent.remove"),
            ["forget"] = LocalizationManager.Text("agent.forget"),
            ["forgetHint"] = LocalizationManager.Text("agent.forget_hint"),
            ["change"] = LocalizationManager.Text("agent.change"),
            ["start"] = LocalizationManager.Text("agent.start"),
            ["choose"] = LocalizationManager.Text("agent.choose"),
            ["hint"] = LocalizationManager.Text("agent.hint"),
            ["multiple"] = LocalizationManager.Text("agent.multiple")
        };
        options["quick"] = LocalizationManager.Text("projects.quick");
        options["name"] = LocalizationManager.Text("projects.name");
        options["note"] = LocalizationManager.Text("projects.note");
        options["save"] = LocalizationManager.Text("projects.save");
        options["create"] = LocalizationManager.Text("projects.create");
        options["empty"] = LocalizationManager.Text("projects.empty");
        options["back"] = LocalizationManager.Text("projects.back");
        options["scratch"] = LocalizationManager.Text("projects.scratch");
        options["private"] = LocalizationManager.Text("projects.private");
        options["style"] = LocalizationManager.Text("projects.style");
        options["required"] = LocalizationManager.Text("projects.required");
        options["shared"] = LocalizationManager.Text("projects.shared");
        options["optional"] = LocalizationManager.Text("projects.optional");
        options["accountExtras"] = LocalizationManager.Text("projects.accountExtras");
        AddSheetPalette(options);
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var center = NSNotificationCenter.DefaultCenter;
        using var response = new NSString("AIUsage.AgentChosen");
        using var observer = center.AddObserver(response, note => result.TrySetResult(note.Object?.ToString()));
        try
        {
            using var request = new NSString("AIUsage.AgentProject");
            using var json = new NSString(JsonFileUtility.Serialize(options));
            center.PostNotificationName(request, json);
            return await result.Task is { } value ? JsonFileUtility.Deserialize<string[][]>(value) : null;
        }
        finally { center.RemoveObserver(observer); }
    }

    // Storage selection still uses a plain system folder picker.
    private async Task<string?> PickMacFolderAsync(string messageKey)
    {
        if (_menuLibrary == IntPtr.Zero) throw new InvalidOperationException();
        var selection = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var center = NSNotificationCenter.DefaultCenter;
        using var response = new NSString("AIUsage.ProjectChosen");
        using var observer = center.AddObserver(response, note => selection.TrySetResult(note.Object?.ToString()));
        try
        {
            using var request = new NSString("AIUsage.ChooseProject");
            using var labels = NSArray.FromStrings([LocalizationManager.Text(messageKey),
                LocalizationManager.Text("workspace.choose_project")]);
            center.PostNotificationName(request, labels);
            var path = await selection.Task;
            if (path != null && !Path.IsPathFullyQualified(path)) throw new InvalidOperationException();
            return path;
        }
        finally { center.RemoveObserver(observer); }
    }
}
#endif
