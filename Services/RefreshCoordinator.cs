namespace AIUsageMonitor.Services;

internal readonly record struct RefreshKey(AiProvider Provider, string? AccountId);
internal enum RefreshPriority { Background, Manual }
internal enum RefreshPhase { Queued, Running, Idle }

internal sealed record RefreshRequest(
    RefreshKey Key,
    Func<CancellationToken, Task> ExecuteAsync,
    int Attempts,
    TimeSpan Timeout,
    Action<RefreshPhase, Exception?> OnPhaseChanged,
    Func<Exception, CancellationToken, Task<bool>>? RecoverAsync = null,
    Func<Exception, bool>? ShouldRetry = null);

// The window owns this coordinator and calls it only on the UI thread. Awaiting provider
// operations keeps the UI responsive while their results and queue state stay ordered.
internal sealed class RefreshCoordinator(int maxConcurrency)
{
    private sealed class Job(RefreshRequest request, RefreshPriority priority)
    {
        internal RefreshRequest Request { get; } = request;
        internal RefreshPriority Priority { get; set; } = priority;
        internal CancellationTokenSource Cancellation { get; } = new();
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal LinkedListNode<Job>? Pending { get; set; }
        internal bool StartedInBackground { get; set; }
    }

    private readonly Dictionary<RefreshKey, Job> _jobs = new();
    private readonly LinkedList<Job> _manual = new();
    private readonly LinkedList<Job> _background = new();
    private readonly Dictionary<RefreshKey, TaskCompletionSource> _exclusive = new();
    private int _maxConcurrency = maxConcurrency;
    private int _active;
    private int _activeBackground;
    private bool _stopped;

    internal event Action<AiProvider>? ProviderIdle;

    internal void SetMaxConcurrency(int value)
    {
        _maxConcurrency = value;
        Pump();
    }

    internal Task Enqueue(RefreshRequest request, RefreshPriority priority)
    {
        if (_stopped || _exclusive.ContainsKey(request.Key) || _exclusive.ContainsKey(new(request.Key.Provider, null)))
            return Task.FromCanceled(new CancellationToken(canceled: true));

        if (_jobs.TryGetValue(request.Key, out var existing))
        {
            if (priority == RefreshPriority.Manual && existing.Priority == RefreshPriority.Background)
            {
                existing.Priority = priority;
                if (existing.Pending is { } pending)
                {
                    _background.Remove(pending);
                    existing.Pending = _manual.AddLast(existing);
                }
                Pump();
            }
            return existing.Completion.Task;
        }

        var job = new Job(request, priority);
        _jobs.Add(request.Key, job);
        job.Pending = (priority == RefreshPriority.Manual ? _manual : _background).AddLast(job);
        request.OnPhaseChanged(RefreshPhase.Queued, null);
        Pump();
        return job.Completion.Task;
    }

    internal async Task RunExclusiveAsync(RefreshKey key, Func<Task> action)
    {
        while (!_stopped && _exclusive.FirstOrDefault(entry => Overlaps(entry.Key, key)).Value is { } overlapping)
            await overlapping.Task;
        if (_stopped)
            throw new OperationCanceledException();

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _exclusive.Add(key, completion);
        try
        {
            var jobs = _jobs.Values.Where(job => Overlaps(job.Request.Key, key)).ToArray();
            await CancelJobsAsync(jobs);
            if (_stopped)
                throw new OperationCanceledException();
            await action();
        }
        finally
        {
            _exclusive.Remove(key);
            completion.TrySetResult();
        }
    }

    private static bool Overlaps(RefreshKey left, RefreshKey right) =>
        left.Provider == right.Provider &&
        (left.AccountId is null || right.AccountId is null || left.AccountId == right.AccountId);

    internal void CancelBackground()
    {
        var jobs = _jobs.Values.Where(job => job.Priority == RefreshPriority.Background).ToArray();
        _ = CancelJobsAsync(jobs);
    }

    internal Task CancelAsync(RefreshKey key) =>
        _jobs.TryGetValue(key, out var job) ? CancelAsync(job) : Task.CompletedTask;

    internal Task StopAsync()
    {
        _stopped = true;
        var exclusive = _exclusive.Values.Select(work => work.Task).ToArray();
        return Task.WhenAll(exclusive.Append(CancelJobsAsync(_jobs.Values.ToArray())));
    }

    private Task CancelJobsAsync(IEnumerable<Job> jobs) =>
        Task.WhenAll(jobs.OrderBy(job => job.Pending is null).Select(CancelAsync));

    private async Task CancelAsync(Job job)
    {
        if (!_jobs.TryGetValue(job.Request.Key, out var current) || !ReferenceEquals(current, job))
            return;

        job.Cancellation.Cancel();
        if (job.Pending is { } pending)
        {
            pending.List!.Remove(pending);
            Finish(job, null);
        }
        try
        {
            await job.Completion.Task;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error("Refresh failed while canceling", ex);
        }
    }

    private void Pump()
    {
        // Refreshes requested by the user take the next free slot. Automatic work
        // is staggered to keep CLI startup and quota rendering from spiking together.
        while (!_stopped && _active < _maxConcurrency &&
               (_manual.First ?? (_activeBackground == 0 ? _background.First : null)) is { } node)
        {
            node.List!.Remove(node);
            var job = node.Value;
            job.Pending = null;
            job.StartedInBackground = job.Priority == RefreshPriority.Background;
            _active++;
            if (job.StartedInBackground)
                _activeBackground++;
            _ = RunAsync(job);
        }
    }

    private async Task RunAsync(Job job)
    {
        // Always yield before starting so enqueueing a batch registers every key
        // before completion can notify the provider's persistence callback.
        await Task.Yield();
        var request = job.Request;
        var token = job.Cancellation.Token;
        Exception? failure = null;
        bool succeeded = false;
        try
        {
            token.ThrowIfCancellationRequested();
            request.OnPhaseChanged(RefreshPhase.Running, null);
            try
            {
                await ExecuteWithRetryAsync(request, token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && request.RecoverAsync is not null)
            {
                if (!await request.RecoverAsync(ex, token))
                    throw;
                await ExecuteWithRetryAsync(request with { Attempts = 1 }, token);
            }
            succeeded = true;
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            _active--;
            if (job.StartedInBackground)
                _activeBackground--;
            Finish(job, failure, succeeded);
            Pump();
        }
    }

    private void Finish(Job job, Exception? failure, bool succeeded = false)
    {
        var key = job.Request.Key;
        bool canceled = !succeeded && job.Cancellation.IsCancellationRequested;
        _jobs.Remove(key);
        job.Cancellation.Dispose();
        try
        {
            job.Request.OnPhaseChanged(RefreshPhase.Idle, canceled ? new OperationCanceledException() : failure);
            if (!_jobs.Keys.Any(item => item.Provider == key.Provider))
                ProviderIdle?.Invoke(key.Provider);
        }
        catch (Exception ex)
        {
            failure ??= ex;
        }

        if (canceled)
            job.Completion.TrySetCanceled();
        else if (failure is not null)
            job.Completion.TrySetException(failure);
        else
            job.Completion.TrySetResult();
    }

    private static async Task ExecuteWithRetryAsync(RefreshRequest request, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(request.Timeout);
            try
            {
                await request.ExecuteAsync(deadline.Token);
                return;
            }
            catch (Exception ex) when (!token.IsCancellationRequested && (request.ShouldRetry?.Invoke(ex) ?? true))
            {
                if (attempt == request.Attempts)
                {
                    if (ex is OperationCanceledException && deadline.IsCancellationRequested)
                        throw new TimeoutException($"Refresh timed out after {request.Timeout.TotalSeconds} seconds.", ex);
                    throw;
                }
            }
            await Task.Delay(TimeSpan.FromMilliseconds(1500), token);
        }
    }
}
