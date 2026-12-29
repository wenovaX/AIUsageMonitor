namespace AIUsageMonitor.Services;

// Called on the UI dispatcher. Changing the interval cancels only the wait,
// never an in-flight read. A new loop waits for the old pass to finish.
internal sealed class RefreshSchedule(Func<Task> refresh, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private CancellationTokenSource? _timer;
    private TimeSpan? _interval;
    private Task _pass = Task.CompletedTask;
    private Task _loop = Task.CompletedTask;

    internal Task StopAsync()
    {
        Set(null);
        return Task.WhenAll(_loop, _pass);
    }

    internal void Set(TimeSpan? interval, bool immediate = false)
    {
        if (_interval == interval) return;
        _interval = interval;
        _timer?.Cancel();
        _timer?.Dispose();
        _timer = null;
        if (interval is not { } period) return;
        _timer = new CancellationTokenSource();
        _loop = RunAsync(period, immediate, _timer.Token);
    }

    private async Task RefreshOnceAsync()
    {
        try { await refresh(); }
        catch (Exception ex) { Log.Error("Background refresh failed", ex); }
    }

    private async Task RunAsync(TimeSpan period, bool immediate, CancellationToken token)
    {
        try
        {
            if (!immediate) await _delay(TimeSpan.FromMilliseconds(300), token);
            if (!_pass.IsCompleted) await _pass.WaitAsync(token);
            while (!token.IsCancellationRequested)
            {
                _pass = RefreshOnceAsync();
                await _pass;
                if (token.IsCancellationRequested) return;
                await _delay(period, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Log.Error("Background refresh stopped", ex); }
    }
}
