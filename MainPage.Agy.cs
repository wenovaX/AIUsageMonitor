#if MACCATALYST || WINDOWS_PROJECTS
using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
    private enum AgyLinkIntent { Manual, AfterGoogle, FirstRun, VerifyExisting }
    private enum AgyReadiness { Ready, Missing, Busy, Linked, Repair }

    internal Task ConnectAgyAsync(string? id = null, bool browserConfirmed = false) =>
        TryConnectAgyAsync(id, AgyLinkIntent.Manual, browserConfirmed);

    private AgyReadiness CheckAgy(string? id, AgyLinkIntent intent)
    {
#if MAC_PERSONAL || WINDOWS_PROJECTS
        var profiles = _actions.AgyProfiles;
        if (id != null && profiles.IsBusy(id)) return AgyReadiness.Busy;
#endif
#if WINDOWS_PROJECTS
        if (id != null && intent != AgyLinkIntent.Manual && profiles.HasPrivateProfile(id))
        {
            if (intent == AgyLinkIntent.AfterGoogle) return AgyReadiness.Linked;
            try
            {
                if (profiles.CheckedHome(id) != null)
                    return _actions.AgyInstalled ? AgyReadiness.Linked : AgyReadiness.Missing;
            }
            catch (AgyAuthenticationException) { return AgyReadiness.Repair; }
        }
#endif
        return _actions.AgyInstalled ? AgyReadiness.Ready : AgyReadiness.Missing;
    }

    private async Task<bool> TryConnectAgyAsync(string? id, AgyLinkIntent intent,
        bool browserConfirmed = false, Func<bool>? canContinue = null)
    {
        using var request = _refresh.Operations.TryBegin();
        if (request == null || DocumentationPreview.Enabled) return false;
        var account = id == null ? null : _directory.Find(AiProvider.Antigravity, id) as CloudAccount;
        if (id != null && account == null) return false;
        var visit = TabContentHost.Visit;
        bool anonymous = IsAnonymousMode;
        string? email = account?.email;
        bool Current() => !_refresh.Stopping && !IsMenuOnly && visit == TabContentHost.Visit &&
            anonymous == IsAnonymousMode && (id == null || ReferenceEquals(account, _directory.Find(AiProvider.Antigravity, id))
                && account!.email == email) && (canContinue?.Invoke() ?? true);
        AgyReadiness state;
        try { state = await WithFeedbackAsync(Task.Run(() => CheckAgy(id, intent)), "progress.accounts"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Error($"agy profile check failed ({ex.GetType().Name})");
            if (intent != AgyLinkIntent.AfterGoogle && request.Ready && Current())
                await ShowOperationErrorAsync(new(ErrorKey: "errors.agy_storage"), LocalizationManager.Text("workspace.agy_link"));
            return false;
        }
        if (!request.Ready || !Current()) return false;
        bool offer = intent == AgyLinkIntent.AfterGoogle;
        if (offer && state != AgyReadiness.Ready) return false;
        if (state == AgyReadiness.Linked) return true;
#if MAC_PERSONAL || WINDOWS_PROJECTS
        if (state is AgyReadiness.Busy or AgyReadiness.Repair)
        {
#if WINDOWS_PROJECTS
            if (state == AgyReadiness.Repair && account != null) SetAgyRepair(account, true);
#endif
            await ShowProjectErrorAsync(state == AgyReadiness.Busy ? TerminalBusyException.MessageKey : "errors.agy_terminal_login");
            return false;
        }
#endif
        if (state == AgyReadiness.Missing)
        {
            if (await DisplayAlertAsync(LocalizationManager.Text("settings.agy_missing"),
                LocalizationManager.Text(OperatingSystem.IsWindows() ? "login.agy_install_run" : "errors.agy_install"),
                LocalizationManager.Text("settings.agy_install_guide"),
                LocalizationManager.Text("common.cancel")) && request.Ready && Current())
                await OpenLinkAsync(AntigravityCliStatus.InstallGuide);
            return false;
        }
#if WINDOWS_PROJECTS
        // A project selected a specific existing profile. Never replace it
        // silently if its home disappeared while the picker was open.
        if (intent == AgyLinkIntent.VerifyExisting)
        {
            await ShowProjectErrorAsync("errors.terminal_changed");
            return false;
        }
#endif
        if (!browserConfirmed)
        {
            var message = intent switch
            {
                AgyLinkIntent.AfterGoogle => "login.agy_after_google",
                AgyLinkIntent.FirstRun => "login.agy_first_run",
                _ => "login.agy_detail"
            };
            var detail = account == null ? LocalizationManager.Text("login.agy_add")
                : LocalizationManager.Format(message, anonymous ? account.DisplayName : account.email);
            if (!await DisplayAlertAsync(LocalizationManager.Text("workspace.agy_link"), detail,
                LocalizationManager.Text("login.open_browser"),
                LocalizationManager.Text(offer ? "login.agy_later" : "common.cancel"))) return false;
        }

        if (!request.Ready || !Current()) return false;
        BeginLoginWait(account);
        AccountResult? result;
        try
        {
            result = await _actions.ConnectAgyAsync(request, account, anonymous, OnAgyVerified,
                onlyIfUnlinked: intent != AgyLinkIntent.Manual);
        }
        finally { IsLoginWaiting = false; }
        if (_refresh.Stopping || result == null) return false;
        if (result.Account != null)
        {
            _providerSnapshots.Invalidate(result.Account);
#if WINDOWS_PROJECTS
            if (intent != AgyLinkIntent.AfterGoogle) QueueInitialRefresh(AiProvider.Antigravity, result.Account);
#endif
            NotifyStatsChanged();
            RenderWorkspaceOverview();
        }
        await ShowOperationErrorAsync(result, LocalizationManager.Text("workspace.agy_link"));
        return result is { ErrorKey: null, Account: not null } && Current() &&
            (account == null || ReferenceEquals(account, result.Account));
    }

#if WINDOWS_PROJECTS
    private void SetAgyRepair(CloudAccount account, bool needed)
    {
        if (_refresh.Stopping || account.AgyNeedsRelink == needed ||
            !ReferenceEquals(_directory.Find(AiProvider.Antigravity, account.id), account)) return;
        account.AgyNeedsRelink = needed;
        _providerSnapshots.Invalidate(account);
        RenderWorkspaceOverview();
    }
#endif

    private void OnAgyVerified(CloudAccount account)
    {
#if WINDOWS_PROJECTS
        account.AgyNeedsRelink = false;
#endif
        IsLoginWaiting = false;
        UpdateDisplayIndices();
        _providerSnapshots.Invalidate(account);
        RenderWorkspaceOverview();
        ShowLoginNotice(AiProvider.Antigravity, "login.agy_verified");
#if MACCATALYST
        // Catalyst may report IsActivated while the browser is frontmost.
        if (!_menuOnly)
            Foundation.NSNotificationCenter.DefaultCenter.PostNotificationName(
                new Foundation.NSString("AIUsage.LoginVerified"), null);
#endif
    }
}
#endif
