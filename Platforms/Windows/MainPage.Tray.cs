using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using H.NotifyIcon.Core;

namespace AIUsageMonitor;

public partial class MainPage
{
    private bool _trayRefreshing;

    private void PopulateTrayMenu(ICollection<PopupItem> items)
    {
        var accounts = ReadProviderAccounts().Where(a => _directory.Registry.Supports(a.Provider)).ToArray();
        var refresh = LocalizationManager.Text("dashboard.refresh_all_tooltip");
        if (_refresh.IsOffline) refresh = $"{LocalizationManager.Text("workspace.offline")} · {refresh}";
        items.Add(new PopupMenuItem(refresh, async (_, _) => await RefreshFromTrayAsync())
        {
            Enabled = CanRefreshFromTray && accounts.Any(a => a.CanRefresh)
        });
        items.Add(new PopupMenuItem($"{LocalizationManager.Text("settings.background_refresh")} · {NotificationSettings.RefreshIntervalDisplay}",
            (_, _) =>
            {
                if (!_refresh.Stopping)
                    NotificationSettings.EnableBackgroundRefresh = !NotificationSettings.EnableBackgroundRefresh;
            })
        {
            Checked = NotificationSettings.EnableBackgroundRefresh,
            Enabled = !_refresh.Stopping
        });
        items.Add(new PopupMenuSeparator());
        AppendTrayAccounts(items, accounts, IsAnonymousMode, DateTimeOffset.Now);
    }

    private bool CanRefreshFromTray => !_trayRefreshing && _refresh.Loaded && !_refresh.Stopping && !_refresh.IsOffline;

    private async Task RefreshFromTrayAsync()
    {
        if (!CanRefreshFromTray) return;
        _trayRefreshing = true;
        try
        {
            if (ActiveWorkspace is { } home) await home.RefreshAllAsync(RefreshSource.Tray);
            else await RefreshWorkspaceAsync(RefreshTrace.Start(RefreshSource.Tray));
        }
        finally { _trayRefreshing = false; }
    }

    private void AppendTrayAccounts(ICollection<PopupItem> items, ProviderAccount[] accounts, bool anonymous, DateTimeOffset now)
    {
        if (accounts.Length == 0)
        {
            items.Add(TrayInfo(LocalizationManager.Text("workspace.accounts_empty")));
            return;
        }

        // Keep small lists expanded. Larger lists show each account's remaining
        // quotas immediately, with the full breakdown one hover away.
        const int pageSize = 20;
        bool compact = accounts.Length > 4;
        int cloud = 0, codex = 0, api = 0;
        var list = items;
        for (int i = 0; i < accounts.Length; i++)
        {
            if (accounts.Length > pageSize && i % pageSize == 0)
            {
                var page = new PopupSubMenu($"{i + 1}–{Math.Min(i + pageSize, accounts.Length)}   /   {accounts.Length}");
                items.Add(page);
                list = page.Items;
            }
            if (!compact && i > 0) list.Add(new PopupMenuSeparator());

            var account = accounts[i];
            // Never read the user's alias in anonymous mode. API projects share one index.
            string name = !anonymous ? _workspaceHomeViewModel.ReadAlias(account) ?? account.DisplayName
                : account.Provider switch
                {
                    AiProvider.Codex => LocalizationManager.Format("codex.anonymous_user", ++codex),
                    AiProvider.GeminiApi or AiProvider.OpenAiApi => LocalizationManager.Format("api_projects.anonymous", ++api),
                    _ => $"Account {++cloud}"
                };
            AppendTrayAccount(list, account, name, compact, now);
        }
    }

    private void AppendTrayAccount(ICollection<PopupItem> list, ProviderAccount account, string name, bool compact, DateTimeOffset now)
    {
        string? state = _refresh.IsPaused(new(account.Provider, account.Id)) ? LocalizationManager.Text("workspace.waiting_network")
            : account.IsRefreshing || account.IsRefreshQueued ? LocalizationManager.Text("workspace.refreshing")
            : account.HasError ? LocalizationManager.Text("workspace.refresh_failed")
            : account.LastUpdated?.ToString("HH:mm");
        string? connection = account.Provider != AiProvider.Antigravity ? null :
            account.AgyNeedsRelink ? LocalizationManager.Text("workspace.agy_relink") :
            account.HasGoogleLogin && !account.AgyLinked ? LocalizationManager.Text("tray.google_only") : null;
        string title = string.Join("   ·   ", new[] { account.Descriptor.Label, name, account.PlanDisplay, connection, state }
            .Where(value => !string.IsNullOrWhiteSpace(value)));

        if (compact)
        {
            var windows = ProviderQuotaSummary.OverviewQuotas(account);
            if (!account.HasError && windows.Any(q => q.CachedUntil.HasValue && !QuotaDisplay.IsResetDue(q, now)))
                title += "   ·   " + LocalizationManager.Text("workspace.quota_cached");
            var remaining = account.ApiMetrics?.Value ?? QuotaDisplay.CompactRemaining(windows, now);
            if (!account.HasError && remaining.Length > 0) title += "     " + remaining;
            var details = new PopupSubMenu(MenuText(title));
            list.Add(details);
            list = details.Items;
        }
        else list.Add(TrayInfo(title));

        if (account.ApiMetrics is { } metrics && !account.HasError)
        {
            list.Add(TrayInfo($"    {metrics.Label}    {metrics.Value}"));
            list.Add(TrayInfo($"    {metrics.SecondaryLabel}    {metrics.SecondaryValue}"));
        }
        else if (account.Quotas.Count == 0)
            list.Add(TrayInfo("    " + LocalizationManager.Text("workspace.no_snapshot")));
        else
            foreach (var (period, countdown, remaining) in QuotaDisplay.MenuQuotas(account, now))
                list.Add(TrayInfo($"    {period}    {countdown}    {remaining}"));
    }

    private static string MenuText(string text) => text.ReplaceLineEndings(" ").Replace('\t', ' ').Replace("&", "&&");

    private static PopupMenuItem TrayInfo(string text) => new() { Text = MenuText(text), Enabled = false };
}
