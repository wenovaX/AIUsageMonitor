using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
    private readonly SemaphoreSlim _resetScheduleChanged = new(0, 1);

    private async Task RunResetRefreshLoopAsync(CancellationToken token)
    {
        // Keep the regular polling cadence independent of individual window resets.
        var attempted = new Dictionary<RefreshKey, DateTimeOffset>();
        var active = new HashSet<RefreshKey>();
        var delay = QuotaWindows.ResetGrace;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _resetScheduleChanged.WaitAsync(delay, token);
                if (token.IsCancellationRequested || _isShuttingDown || !NotificationSettings.EnableBackgroundRefresh) return;

                var now = DateTimeOffset.UtcNow;
                // Recheck for newly linked accounts and clock changes after sleep.
                delay = QuotaWindows.CheckInterval;
                var accounts = ReadProviderAccounts();
                if (attempted.Count != 0)
                {
                    active.Clear();
                    foreach (var account in accounts) active.Add(new(account.Provider, account.Id));
                    foreach (var key in attempted.Keys)
                        if (!active.Contains(key)) attempted.Remove(key);
                    active.Clear();
                }

                foreach (var account in accounts)
                {
                    if (account.IsRefreshing || account.IsRefreshQueued || account.HasError ||
                        account.RequiresSubscription || !ProviderAvailability.Supports(account.Provider)) continue;

                    var key = new RefreshKey(account.Provider, account.Id);
                    var through = attempted.GetValueOrDefault(key);
                    if (account.LastUpdated is { } updated && new DateTimeOffset(updated) > through)
                        through = new DateTimeOffset(updated);
                    if (ProviderQuotaSummary.NextReset(account.Quotas, through) is not { } reset) continue;

                    var wait = reset - now + QuotaWindows.ResetGrace;
                    if (wait > TimeSpan.Zero)
                    {
                        if (wait < delay) delay = TimeSpan.FromMilliseconds(Math.Ceiling(wait.TotalMilliseconds));
                        continue;
                    }
                    if (FindWorkspaceAccount(account.Provider, account.Id) is not { } stored) continue;
                    // One request covers all elapsed windows, even if the CLI returns the old timestamp.
                    attempted[key] = now;
                    _ = RefreshStoredAccountAsync(account.Provider, stored, RefreshPriority.Background);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                Log.Error("Reset refresh scheduling failed", ex);
                delay = QuotaWindows.CheckInterval;
            }
        }
    }
}
