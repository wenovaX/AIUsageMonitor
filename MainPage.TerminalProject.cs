#if MAC_PERSONAL || WINDOWS_PROJECTS
using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;

namespace AIUsageMonitor;

public partial class MainPage
{
    internal bool CanStartTerminal(ProviderAccount account) =>
#if DOCUMENTATION_PREVIEW
        Environment.GetCommandLineArgs().Any(arg => arg is "--check-projects" or "--guide") &&
        account.Provider is AiProvider.Codex or AiProvider.Antigravity;
#else
#if !WINDOWS_PROJECTS
        (account.Provider != AiProvider.Antigravity || account.AgyLinked) &&
#endif
        CaptureTerminalProfile(account.Provider, account.Id) != null;
#endif

    internal async Task ChooseProjectAsync(MainPageTabView source,
        (AiProvider Provider, string Id) key, bool fromMenu = false, Guid? selectedId = null, bool quick = false)
    {
        await ChooseProjectCoreAsync(source, key, fromMenu, selectedId, quick, null);
    }

    private async Task ChooseProjectCoreAsync(MainPageTabView source,
        (AiProvider Provider, string Id) key, bool fromMenu, Guid? selectedId, bool quick, TerminalTarget? expectedTarget)
    {
        int visit = TabContentHost.Visit;
        bool anonymous = IsAnonymousMode;
        bool IsCurrent() => !_refresh.Stopping && anonymous == IsAnonymousMode && TabContentHost.Visit == visit && TabContentHost.Content == source && !IsLoginWaiting && (!AccountMenuOverlay.IsVisible || AccountMenuOverlay.InputTransparent) &&
            (source is ProjectsTabView || source is WorkspaceHomeView home && ActiveWorkspace == home &&
                (fromMenu || home.SelectedTerminal == key));
        try
        {
            if (!IsCurrent() || DocumentationPreview.Enabled ||
                CaptureTerminalProfile(key.Provider, key.Id) is not { } profile) return;
#if WINDOWS_PROJECTS
            // Unlinked cards and project picks share this entry point. Wait for
            // the login reservation to finish before reserving the project picker.
            bool repair = profile.Account is CloudAccount { AgyNeedsRelink: true };
            if (profile.Provider == AiProvider.Antigravity)
            {
                bool SameSelection() => IsCurrent() && profile == CaptureTerminalProfile(key.Provider, key.Id);
                var intent = repair ? AgyLinkIntent.Manual :
                    expectedTarget == null ? AgyLinkIntent.FirstRun : AgyLinkIntent.VerifyExisting;
                if (!await TryConnectAgyAsync(key.Id, intent, canContinue: SameSelection) ||
                    !SameSelection() || profile.Account is CloudAccount { AgyNeedsRelink: true }) return;
                // A confirmed repair may replace the home. Resolve the verified profile again.
                if (repair) expectedTarget = null;
            }
#endif
            ProjectLaunch? launch = null;
            TerminalTarget target;
            using (var request = _refresh.Operations.TryBegin())
            {
                if (request == null) return;
                var resolved = await WithFeedbackAsync(Task.Run(() =>
                {
                    var item = profile.Resolve();
                    return (Item: item, Busy: item != null && TerminalSessions.IsHomeBusy(item.Home));
                }), "progress.accounts");
                if (!request.Ready || !IsCurrent()) return;
                if (resolved.Item == null || (expectedTarget != null && resolved.Item != expectedTarget) ||
                    CaptureTerminalProfile(key.Provider, key.Id) != profile)
                {
                    await ShowProjectErrorAsync("errors.terminal_changed");
                    return;
                }
                target = resolved.Item;
                async Task<bool> StillCurrentAsync() =>
                    await WithFeedbackAsync(TerminalForAsync(key.Provider, key.Id), "progress.accounts") == target &&
                    request.Ready && IsCurrent();
                if (resolved.Busy)
                {
                    await ShowProjectErrorAsync("errors.terminal_busy");
                    return;
                }
                var history = target.History;
                string[][] recent;
                int recentCount;
                try { (recent, recentCount) = quick ? (Array.Empty<string[]>(), 0) : await WithFeedbackAsync(Task.Run(() => history.ChoicesAsync(selectedId)), "progress.projects"); }
                catch (Exception ex)
                {
                    Log.Error($"Project list unavailable ({ex.GetType().Name})");
                    if (IsCurrent() && request.Ready) await ShowProjectErrorAsync("errors.terminal_recent");
                    return;
                }
                if (!await StillCurrentAsync()) return;
                // Privacy can change while project history or the terminal home is loading.
                // Resolve the display name in the same dispatcher turn that presents the sheet.
                var snapshot = ReadProviderAccounts().FirstOrDefault(a => a.Provider == key.Provider && a.Id == key.Id);
                if (snapshot == null) return;
                var display = IsAnonymousMode ? snapshot.DisplayName : _workspaceHomeViewModel.DisplayName(snapshot);
                var choice = await ChooseAgentProjectAsync(target, display, recent,
                    quick ? "quick" : selectedId.HasValue ? "selected" : "recent", recentCount: recentCount);
                if (choice is not [[var mode, var id, var name, var description, var badge], var folders, var forgotten]
                    || !request.Ready) return;
                if (!await StillCurrentAsync())
                {
                    if (IsCurrent() && request.Ready) await ShowProjectErrorAsync("errors.terminal_changed");
                    return;
                }
                if (mode == "quick" && folders.Length == 0) launch = ProjectLaunch.Quick;
                else if (mode is "launch" or "create")
                {
                    if (folders.Length > 0)
                    {
                        try
                        {
                            await WithFeedbackAsync(Task.Run(() => TerminalProjects.Resolve(folders, path => DesktopTerminal.Project(path))), "progress.storage");
                            if (!await StillCurrentAsync()) return;
                        }
                        catch (Exception ex) when (ex is InvalidDataException or IOException or CodexCliException)
                        {
                            if (IsCurrent() && request.Ready) await ShowProjectErrorAsync("errors.terminal_folder");
                            return;
                        }
                    }
                    if (mode == "launch")
                    {
                        var row = recent.Single(r => r[0] == id);
                        if (row.ElementAtOrDefault(2) != folders.FirstOrDefault() || forgotten.Contains(id))
                            throw new InvalidDataException();
                        launch = new(Guid.ParseExact(id, "N"), folders);
                    }
                }
                else if (mode != "cancel") throw new InvalidDataException();
                if (forgotten.Length != 0 || mode == "create")
                {
                    var saved = await request.RunAsync(async () =>
                    {
                        await new ProjectStore().UpdateIfAsync(c =>
                        {
                            bool changed = false;
                            foreach (string old in forgotten)
                            {
                                if (!recent.Take(recentCount).Any(r => r[0] == old)) throw new InvalidDataException();
                                changed |= c.Forget(target.Owner, Guid.ParseExact(old, "N"));
                            }
                            if (mode != "create") return changed;
                            // Extra folders added from an account belong to that account only.
                            var created = c.Add(name, folders.FirstOrDefault(), [], description: description,
                                badge: int.Parse(badge, System.Globalization.CultureInfo.InvariantCulture));
                            launch = new(created.Id, folders);
                            return true;
                        }, request.Token);
                        return new(target.Account);
                    }, "errors.terminal_recent");
                    if (saved == null || _refresh.Stopping || !IsCurrent()) return;
                    if (saved.ErrorKey is { } error) { await ShowProjectErrorAsync(error); return; }
                }
            }
            if (launch == null || !IsCurrent()) return;
#if WINDOWS_PROJECTS
            var options = await ChooseTerminalOptionsAsync(profile, target, launch, IsCurrent);
            if (options == null || !IsCurrent()) return;
#else
            TerminalLaunchOptions? options = null;
#endif
            await WithFeedbackAsync(LaunchTerminalAsync(target, launch, options), "progress.terminal");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error($"CLI terminal request failed ({ex.GetType().Name})");
            if (IsCurrent()) await ShowProjectErrorAsync("errors.terminal_launch");
        }
    }

    private Task ShowProjectErrorAsync(string key) => DisplayAlertAsync(
        LocalizationManager.Text("workspace.terminal"), LocalizationManager.Text(key), LocalizationManager.Text("common.ok"));
}
#endif
