using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

// Mac quota deadlines are independent of the polling interval. Keep the last
// attempted deadline across schedule changes, including toggling polling off.
internal sealed class ResetRefreshSchedule(AccountDirectory directory, Func<IReadOnlyList<ProviderAccount>> read,
    Action<AiProvider, IRefreshableAccount> refresh)
{
    private readonly SemaphoreSlim _changed = new(0, 1);
    private readonly Dictionary<RefreshKey, DateTimeOffset> _attempted = new();
    private readonly HashSet<RefreshKey> _active = [];
    private CancellationTokenSource? _timer;
    private Task _loop = Task.CompletedTask;

    internal void Start()
    {
        if (_timer != null) return;
        _timer = new();
        _loop = RunAsync(_timer.Token);
    }

    internal Task StopAsync()
    {
        _timer?.Cancel();
        _timer?.Dispose();
        _timer = null;
        return _loop;
    }

    internal void Wake()
    {
        if (_timer != null && _changed.CurrentCount == 0) _changed.Release();
    }

    private async Task RunAsync(CancellationToken token)
    {
        var delay = QuotaWindows.ResetGrace;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _changed.WaitAsync(delay, token);
                if (token.IsCancellationRequested) return;

                var now = DateTimeOffset.UtcNow;
                // Recheck for newly linked accounts and clock changes after sleep.
                delay = QuotaWindows.CheckInterval;
                var accounts = read();
                if (_attempted.Count != 0)
                {
                    _active.Clear();
                    foreach (var account in accounts) _active.Add(new(account.Provider, account.Id));
                    foreach (var key in _attempted.Keys)
                        if (!_active.Contains(key)) _attempted.Remove(key);
                    _active.Clear();
                }

                foreach (var account in accounts)
                {
                    if (account.IsRefreshing || account.IsRefreshQueued || account.HasError ||
                        account.RequiresSubscription || !directory.Registry.CanRefresh(account.Provider)) continue;

                    var key = new RefreshKey(account.Provider, account.Id);
                    var through = _attempted.GetValueOrDefault(key);
                    if (account.LastUpdated is { } updated && new DateTimeOffset(updated) > through)
                        through = new DateTimeOffset(updated);
                    if (ProviderQuotaSummary.NextReset(account.Quotas, through) is not { } reset) continue;

                    var wait = reset - now + QuotaWindows.ResetGrace;
                    if (wait > TimeSpan.Zero)
                    {
                        if (wait < delay) delay = TimeSpan.FromMilliseconds(Math.Ceiling(wait.TotalMilliseconds));
                        continue;
                    }
                    if (directory.Find(account.Provider, account.Id) is not { } stored) continue;
#if MAC_PERSONAL || WINDOWS_PROJECTS
                    var profile = TerminalProtection.Profile.Capture(stored);
                    if (profile != default && await Task.Run(profile.IsBusy, token)) continue;
                    if (token.IsCancellationRequested) return;
                    if (!ReferenceEquals(directory.Find(account.Provider, account.Id), stored) ||
                        profile != TerminalProtection.Profile.Capture(stored) ||
                        stored.last_updated != account.LastUpdated || stored.IsRefreshing || stored.IsRefreshQueued) continue;
#endif
                    // One request covers all elapsed windows, even if the CLI returns the old timestamp.
                    _attempted[key] = now;
                    refresh(account.Provider, stored);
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
