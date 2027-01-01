#if DOCUMENTATION_PREVIEW
using AIUsageMonitor.Localization;
using AIUsageMonitor.PlatformImplementations;
using AIUsageMonitor.Services;
using H.NotifyIcon.Core;
using VirtualKey = Windows.System.VirtualKey;

namespace AIUsageMonitor;

public partial class MainPage
{
    private void CheckWindowsTrayAndShortcuts()
    {
        if (WindowsTrayMenu.MenuPosition(new(65535, 65436), IconVersion.Vista) != new System.Drawing.Point(-1, -100))
            throw new InvalidOperationException("Tray opened outside the secondary display.");
        var menu = WindowsTrayMenu.Create(ShowAppCommand, ExitAppCommand, PopulateTrayMenu);
        if (menu.Items.First() is not PopupMenuItem { Enabled: true } ||
            menu.Items.Last() is not PopupMenuItem { Enabled: true } ||
            menu.Items.ElementAt(2) is not PopupMenuItem background ||
            background.Checked != NotificationSettings.EnableBackgroundRefresh ||
            !background.Text.Contains(NotificationSettings.RefreshIntervalDisplay))
            throw new InvalidOperationException("Tray command layout or background interval changed.");

        var now = DateTimeOffset.UtcNow;
        var sample = new ProviderAccount(AiProvider.Antigravity, "private-id", "private-name", false, now.LocalDateTime,
            [new("gemini", 12, 100, now.AddMinutes(7), WindowDurationSeconds: QuotaWindows.FiveHourWindow),
             new("gemini", 23, 100, now.AddDays(2), WindowDurationSeconds: QuotaWindows.WeeklyWindow)],
            Email: "private@example.invalid", Notice: "private-notice", HasGoogleLogin: true);
        var rows = new List<PopupItem>();
        AppendTrayAccounts(rows, [sample, sample with { HasError = true, AgyNeedsRelink = true },
            sample with { IsRefreshQueued = true }, sample with { Quotas = [] }], true, now);
        string snapshot = string.Join("\n", rows.OfType<PopupMenuItem>().Select(i => i.Text));
        if (snapshot.Contains("private") || !snapshot.Contains("88%") || !snapshot.Contains("77%") ||
            !snapshot.Contains(LocalizationManager.Text("workspace.refresh_failed")) ||
            !snapshot.Contains(LocalizationManager.Text("workspace.refreshing")) ||
            !snapshot.Contains(LocalizationManager.Text("workspace.no_snapshot")) ||
            !snapshot.Contains(LocalizationManager.Text("tray.google_only")) ||
            !snapshot.Contains(LocalizationManager.Text("workspace.agy_relink")) ||
            snapshot.Contains(LocalizationManager.Text("workspace.agy_required")))
            throw new InvalidOperationException("Anonymous tray snapshot changed.");
        rows.Clear();
        AppendTrayAccounts(rows, Enumerable.Repeat(sample, 43).ToArray(), true, now);
        var entries = rows.OfType<PopupSubMenu>().SelectMany(page => page.Items).OfType<PopupSubMenu>().ToArray();
        if (rows.Count != 3 || entries.Length != 43 || entries.Any(row => row.Items.Count != 2 ||
                row.Text.Contains("private") || !row.Text.Contains("88% / 77%")))
            throw new InvalidOperationException("Tray pagination lost an account.");

        if (MatchWorkspaceShortcut(VirtualKey.R, true, false, false, false) != WorkspaceShortcut.Refresh ||
            MatchWorkspaceShortcut(VirtualKey.R, true, true, false, false) != null ||
            MatchWorkspaceShortcut(VirtualKey.R, true, false, false, true) != null ||
            MatchWorkspaceShortcut(VirtualKey.R, false, false, false, false) != null ||
            MatchWorkspaceShortcut(VirtualKey.R, true, false, true, false) != null ||
            MatchWorkspaceShortcut(VirtualKey.F5, false, false, false, false) != WorkspaceShortcut.Refresh ||
            MatchWorkspaceShortcut(VirtualKey.F5, true, false, false, false) != null ||
            MatchWorkspaceShortcut(VirtualKey.F5, false, true, false, false) != null ||
            MatchWorkspaceShortcut(VirtualKey.F5, false, false, true, false) != null ||
            MatchWorkspaceShortcut(VirtualKey.F5, false, false, false, true) != null ||
            MatchWorkspaceShortcut(VirtualKey.T, true, false, false, false) != null ||
#if WINDOWS_PROJECTS
            MatchWorkspaceShortcut(VirtualKey.T, true, true, false, false) != WorkspaceShortcut.Terminal ||
#else
            MatchWorkspaceShortcut(VirtualKey.T, true, true, false, false) != null ||
#endif
            !IsEditing(new Microsoft.UI.Xaml.Controls.TextBox()))
            throw new InvalidOperationException("Workspace shortcut routing changed.");
    }
}
#endif
