using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
    private enum WorkspaceShortcut { Refresh, Terminal }

    // Native adapters identify the key and native popups. Only keyboard commands
    // use these guards: a project picker may already own an account operation.
    private bool TryWorkspaceShortcut(WorkspaceShortcut command, RefreshSource source = RefreshSource.Shortcut)
    {
        if (ActiveWorkspace is not { } home || !home.AllowsWorkspaceShortcut(source) ||
            _refresh.Operations.Busy || AccountMenuOverlay.IsVisible ||
            Navigation.ModalStack.Count != 0)
            return false;

        switch (command)
        {
            case WorkspaceShortcut.Refresh when home.CanRefreshAll:
                _ = RunShortcutAsync(() => home.RefreshAllAsync(source));
                return true;
#if MAC_PERSONAL || WINDOWS_PROJECTS
            case WorkspaceShortcut.Terminal when home.CanOpenSelectedTerminal && home.SelectedTerminal is { } key:
                if (_directory.Find(key.Provider, key.Id) is not { } account ||
                    account is Models.CloudAccount { AgyNeedsRelink: true }) return false;
                _ = RunShortcutAsync(home.OpenSelectedTerminalAsync);
                return true;
#endif
            default:
                return false;
        }
    }

    private static async Task RunShortcutAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { Log.Error("Workspace shortcut failed", ex); }
    }
}
