#if MAC_PERSONAL || WINDOWS_PROJECTS
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
    private sealed record TerminalTarget(ProjectOwner Owner, IRefreshableAccount Account,
        string Email, string Home, Guid? CodexProfile)
    {
        internal AiProvider Provider => Owner.Provider;
        internal TerminalProjects History => new(Owner);
    }

    // Capture the exact generation before showing the folder picker. Recheck after
    // every asynchronous handoff, including when the supervisor holds the lock.
    private sealed record TerminalProfile(ProjectOwner Owner, string Id, IRefreshableAccount Account,
        string Email, Guid? CodexProfile)
    {
        internal AiProvider Provider => Owner.Provider;

        // Only the captured identifiers are used for I/O. The account reference
        // is opaque here and is checked against the UI directory before launch.
        internal TerminalTarget? Resolve()
        {
            var home = CodexProfile is Guid profile ? LocalAppData.CheckedProfileDirectory(profile)
                : AntigravityProfiles.Current.CurrentHome(Id);
            return home == null ? null : new(Owner, Account, Email, home, CodexProfile);
        }
    }

    private TerminalProfile? CaptureTerminalProfile(AiProvider provider, string id)
    {
        if (ProjectOwner.ForAccount(provider, id) is not { } owner) return null;
        return _directory.Find(provider, id) switch
        {
            CodexAccount { CliProfileId: Guid profile, HasCredentialConflict: false } row when provider == AiProvider.Codex &&
                profile != Guid.Empty && !string.IsNullOrWhiteSpace(row.email) =>
                new(owner, id, row, row.email, profile),
            CloudAccount { HasCredentialConflict: false } row when provider == AiProvider.Antigravity && !string.IsNullOrWhiteSpace(row.email) =>
                new(owner, id, row, row.email, null),
            _ => null
        };
    }

    private async Task<TerminalTarget?> TerminalForAsync(AiProvider provider, string id)
    {
        var profile = CaptureTerminalProfile(provider, id);
        if (profile == null || _refresh.Stopping) return null;
        var target = await Task.Run(profile.Resolve);
        return !_refresh.Stopping && CaptureTerminalProfile(provider, id) == profile ? target : null;
    }

    private async Task LaunchTerminalAsync(TerminalTarget target, ProjectLaunch launch)
    {
        using var request = _refresh.Operations.TryBegin();
        if (request == null) return;
        var (owner, account, email, home, profile) = target;
        var provider = owner.Provider;
        TerminalRun? terminal = null;
        string? quick = null;
        var result = await request.RunAsync(async () =>
        {
            var id = account.id;
            var expected = new TerminalProfile(owner, id, account, email, profile);
            var token = request.Token;

            // The handoff runs off the dispatcher. Resolve the home on the worker,
            // then verify the live row on the dispatcher at every handshake step.
            async Task CheckAsync()
            {
                token.ThrowIfCancellationRequested();
                if (expected.Resolve() != target) throw new CodexCliException("errors.terminal_changed");
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    request.Check(provider, account);
                    if (CaptureTerminalProfile(provider, id) != expected)
                        throw new CodexCliException("errors.terminal_changed");
                });
            }

            try
            {
                await request.ExclusiveAsync(new(provider, id), account, () => Task.Run(async () =>
                {
                    await CheckAsync();
                    if (TerminalSessions.IsHomeBusy(home)) throw new TerminalBusyException();
                    var executable = profile is Guid codex
                        ? await _codexCli.VerifyTerminalAsync(codex, email, token)
                        : await AntigravityProfiles.Current.VerifyTerminalAsync(id, home, email, token);
                    await CheckAsync();
                    var folders = launch.Folders;
                    bool managed = folders.Length == 0;
                    if (managed)
                    {
                        var path = AgentWorkspace.Prepare(AgentWorkspace.Root, owner, launch.Id);
                        if (launch.Id == null) quick = path;
                        folders = [path];
                    }
                    TerminalProjects.Resolve(folders, path => DesktopTerminal.Project(path, managed));
                    terminal = await DesktopTerminal.StartAsync(provider, executable, home, folders, managed, CheckAsync, token);
                }, token));
#if WINDOWS_PROJECTS
                if (account is CloudAccount cloud) SetAgyRepair(cloud, false);
#endif
                // Save only after a confirmed spawn. A history write failure must
                // never detach the watcher from a running terminal.
                try { await Task.Run(() => new TerminalProjects(owner).RememberAsync(launch)); }
                catch (Exception ex)
                {
                    Log.Error($"Project history not saved ({ex.GetType().Name})");
                    return new(account, "errors.terminal_history");
                }
                return new(account);
            }
#if WINDOWS_PROJECTS
            catch (AgyAuthenticationException) when (provider == AiProvider.Antigravity)
            {
                if (account is CloudAccount cloud && CaptureTerminalProfile(provider, id) == expected)
                    SetAgyRepair(cloud, true);
                return new(ErrorKey: "errors.agy_terminal_login");
            }
            catch (InvalidDataException) { return new(ErrorKey: "errors.terminal_launch"); }
#else
            catch (InvalidDataException) when (provider == AiProvider.Antigravity)
            { return new(ErrorKey: "errors.agy_terminal_login"); }
#endif
            catch (CodexCliException ex) { return new(ErrorKey: ex.MessageKey); }
        }, "errors.terminal_launch");

        if (terminal != null) _ = WatchTerminalAsync(target, terminal, quick);
        else if (quick != null) await Task.Run(() => AgentWorkspace.DropEmptyQuickFolder(quick));
        if (result?.ErrorKey is { } error && !_refresh.Stopping) await ShowProjectErrorAsync(error);
    }

    private void ResumeTerminals()
    {
        foreach (var account in CodexAccounts) _ = ResumeAsync(AiProvider.Codex, account);
        foreach (var account in Accounts) _ = ResumeAsync(AiProvider.Antigravity, account);

        async Task ResumeAsync(AiProvider provider, IRefreshableAccount account)
        {
            try
            {
                var profile = TerminalProtection.Profile.Capture(account);
                if (profile != default && await Task.Run(profile.IsBusy) &&
                    await TerminalForAsync(provider, account.id) is { } target && ReferenceEquals(target.Account, account) &&
                    TerminalProtection.Profile.Capture(account) == profile)
                    _ = WatchTerminalAsync(target, null);
            }
            catch (Exception ex) { Log.Error($"Terminal recovery failed ({ex.GetType().Name})"); }
        }
    }

    // A running child can outlive the monitor. Refresh only its original account
    // once the supervisor and child have both released the same home.
    private async Task WatchTerminalAsync(TerminalTarget target, TerminalRun? run, string? quick = null)
    {
        try
        {
            bool failed = run != null && await run.Failed;
            while (!_refresh.Stopping && await Task.Run(() => TerminalSessions.IsHomeBusy(target.Home))) await Task.Delay(1000);
            if (quick != null && !_refresh.Stopping) await Task.Run(() => AgentWorkspace.DropEmptyQuickFolder(quick));
            if (_refresh.Stopping || await TerminalForAsync(target.Provider, target.Account.id) != target) return;
            if (!_refresh.IsOffline) await _refresh.RefreshAsync(target.Provider, target.Account, RefreshPriority.Manual);
            if (failed && !_refresh.Stopping) await ShowProjectErrorAsync("errors.terminal_exit");
        }
        catch (Exception ex) { Log.Error($"Terminal observation failed ({ex.GetType().Name})"); }
    }
}
#endif
