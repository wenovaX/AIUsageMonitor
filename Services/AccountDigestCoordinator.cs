using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

internal sealed class AccountDigestCoordinator(NotificationService notifications)
{
    private readonly object _sync = new();
    private CancellationTokenSource? _pending;
    private Task _running = Task.CompletedTask;
    private bool _stopped;

    internal void Schedule(Func<List<AccountDigestEntry>> snapshot)
    {
        lock (_sync)
        {
            if (_stopped)
                return;

            _pending?.Cancel();
            _pending?.Dispose();
            _pending = new CancellationTokenSource();
            _running = SendAfterDelayAsync(snapshot, _pending.Token);
        }
    }

    internal async Task StopAsync()
    {
        Task running;
        lock (_sync)
        {
            _stopped = true;
            _pending?.Cancel();
            running = _running;
        }

        try { await running; }
        catch (OperationCanceledException) { }
    }

    private async Task SendAfterDelayAsync(Func<List<AccountDigestEntry>> snapshot, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), token);
            token.ThrowIfCancellationRequested();
            var entries = await MainThread.InvokeOnMainThreadAsync(snapshot);
            await notifications.SendAccountDigestAsync(entries);
            await notifications.ScheduleResetAlertsAsync(entries);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Error("Account digest failed", ex);
        }
    }
}
