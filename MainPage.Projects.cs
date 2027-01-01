#if MAC_PERSONAL || WINDOWS_PROJECTS
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;

namespace AIUsageMonitor;

public partial class MainPage
{
    internal int ProjectVisit => TabContentHost.Visit;
    internal bool IsProjectVisit(ProjectsTabView source, int visit) =>
        !_refresh.Stopping && visit == ProjectVisit && TabContentHost.Content == source && source.IsVisible;

    internal async Task RunProjectAsync(ProjectsTabView source, Guid? id)
    {
        ProviderAccount account;
        TerminalTarget? selectedTarget;
        using (var request = _refresh.Operations.TryBegin())
        {
            if (request == null) return;
            int visit = TabContentHost.Visit;
            bool anonymous = IsAnonymousMode;
            if (DocumentationPreview.Enabled) return;
            var profiles = ReadProviderAccounts().Select(a => (Account: a, Profile: CaptureTerminalProfile(a.Provider, a.Id)))
                .Where(x => x.Profile != null).ToArray();
            var choices = await WithFeedbackAsync(Task.Run(() =>
            {
                var result = new List<AgentChoice>(profiles.Length);
                foreach (var (row, profile) in profiles)
                {
                    try
                    {
                        if (profile!.Resolve() is { } target)
                            result.Add(new(row, profile, target, TerminalSessions.IsHomeBusy(target.Home)));
#if WINDOWS_PROJECTS
                        else if (profile.Provider == AiProvider.Antigravity)
                            result.Add(new(row, profile, null, AntigravityProfiles.Current.IsBusy(profile.Id)));
#endif
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
                    {
                        // A single inaccessible profile must not block the other accounts.
                        Log.Error($"Unavailable terminal profile ({ex.GetType().Name})");
                    }
                }
                return result.ToArray();
            }), "progress.accounts");
            if (!request.Ready || visit != TabContentHost.Visit || TabContentHost.Content != source || IsAnonymousMode != anonymous) return;
            if (choices.Length == 0)
            {
                bool connect = await DisplayAlertAsync(LocalizationManager.Text("workspace.terminal"),
                    LocalizationManager.Text(OperatingSystem.IsWindows() ? "launch_options.connect" : "projects.none"),
                    LocalizationManager.Text("app.add_account"),
                    LocalizationManager.Text("common.cancel"));
                if (!connect || !request.Ready || !IsProjectVisit(source, visit)) return;
                CurrentTab = "Workspace";
                if (TabContentHost.Content is WorkspaceHomeView workspace)
                {
                    int targetVisit = ProjectVisit;
                    // Position the popup after the workspace toolbar has been laid out.
                    Dispatcher.Dispatch(() =>
                    {
                        if (targetVisit == ProjectVisit && TabContentHost.Content == workspace && CanRenderWorkspace)
                            workspace.OpenAccountChoices();
                    });
                }
                return;
            }
            int? choice = await PickAgentAccountAsync(choices, id == null, anonymous);
            if (choice is not int index || !request.Ready || visit != TabContentHost.Visit || TabContentHost.Content != source ||
                IsAnonymousMode != anonymous) return;
            account = choices[index].Account;
            selectedTarget = choices[index].Target;
            if (choices[index].Busy || CaptureTerminalProfile(account.Provider, account.Id) != choices[index].Profile)
            {
                await ShowProjectErrorAsync("errors.terminal_changed");
                return;
            }
        }
        await ChooseProjectCoreAsync(source, (account.Provider, account.Id), fromMenu: false, selectedId: id, quick: id == null,
            expectedTarget: selectedTarget);
    }

    internal async Task ManageProjectAsync(Project? item, string action)
    {
        using var request = _refresh.Operations.TryBegin();
        if (request == null) return;
        if (TabContentHost.Content is not ProjectsTabView source) return;
        int visit = ProjectVisit;
        bool anonymous = IsAnonymousMode;
        bool Current() => IsProjectVisit(source, visit) && anonymous == IsAnonymousMode;
        string T(string key) => LocalizationManager.Text(key);
        var store = new ProjectStore();
        Action<ProjectCatalog> edit;
        if (action == "favorite" && item != null)
            edit = c => c.Favorite(item.Id, !item.IsFavorite);
        else if (action == "delete" && item != null)
        {
            if (!await DisplayAlertAsync(item.Name, T("projects.confirm"), T("projects.delete"), T("common.cancel"))) return;
            edit = c => c.Remove(item.Id);
        }
        else
        {
            string[][] rows = item == null ? [] : [[item.Id.ToString("N"), item.Name,
                .. item.RootPath == null ? Array.Empty<string>() : item.AdditionalFolders.Insert(0, item.RootPath).ToArray()]];
            var answer = await ChooseAgentProjectAsync(null, T("projects.nav"), rows, "edit", item);
            if (!Current() || !request.Ready || answer is not [["edit", _, var name, var description, var badge], var folders, _]) return;
            var root = folders.FirstOrDefault();
            if (item != null && item.RootPath != root && item.RootPath != null &&
                !await DisplayAlertAsync(item.Name, T("projects.change"), T("projects.save"), T("common.cancel"))) return;
            if (!Current() || !request.Ready) return;
            try
            {
                if (folders.Length > 0)
                    await WithFeedbackAsync(Task.Run(() => TerminalProjects.Resolve(folders, path => DesktopTerminal.Project(path))), "progress.storage");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or CodexCliException)
            {
                if (Current() && request.Ready) await ShowProjectErrorAsync("errors.terminal_folder");
                return;
            }
            var style = int.Parse(badge, System.Globalization.CultureInfo.InvariantCulture);
            edit = c =>
            {
                if (item == null) c.Add(name, root, [.. folders.Skip(1)], description: description, badge: style);
                else c.Edit(item.Id, name, root, [.. folders.Skip(1)], item.IsFavorite, description, style);
            };
        }
        if (!request.Ready || !Current()) return;
        var result = await request.RunAsync(async () =>
        {
            var token = request.Token;
            await WithFeedbackAsync(Task.Run(() => store.UpdateAsync(edit, token), token), "progress.updating");
            return new();
        }, "errors.terminal_recent");
        if (Current() && result?.ErrorKey is string error) await ShowProjectErrorAsync(error);
    }
}
#endif
