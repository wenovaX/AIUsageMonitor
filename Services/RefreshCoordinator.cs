namespace AIUsageMonitor.Services;

internal readonly record struct RefreshKey(AiProvider Provider, string? AccountId);
internal enum RefreshPriority { Background, Manual }
internal enum RefreshPhase { Queued, Running, Paused, Idle }

internal sealed record RefreshRequest(
    RefreshKey Key,
    Func<CancellationToken, Task> ExecuteAsync,
    int Attempts,
    TimeSpan Timeout,
    Action<RefreshPhase, Exception?> OnPhaseChanged,
    Func<Exception, CancellationToken, Task<bool>>? RecoverAsync = null,
    Func<Exception, bool>? ShouldRetry = null,
    bool IsolatedAntigravity = false);

// The window owns this coordinator and calls it only on the UI thread. Awaiting provider
// operations keeps the UI responsive while their results and queue state stay ordered.
internal sealed class RefreshCoordinator(int maxConcurrency, bool limitAntigravity = false)
{
    private sealed class Job(RefreshRequest request, RefreshPriority priority)
    {
        internal RefreshRequest Request { get; } = request;
        internal RefreshPriority Priority { get; set; } = priority;
        internal CancellationTokenSource Cancellation { get; } = new();
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal LinkedListNode<Job>? Pending { get; set; }
        internal bool StartedInBackground { get; set; }
#if WINDOWS_PROJECTS
        internal int Runs { get; set; }
#endif
        internal bool CanOverlap => Priority == RefreshPriority.Manual && Request.IsolatedAntigravity;
    }

    private readonly Dictionary<RefreshKey, Job> _jobs = new();
    private readonly LinkedList<Job> _manual = new();
    private readonly LinkedList<Job> _background = new();
    private readonly Dictionary<RefreshKey, TaskCompletionSource> _exclusive = new();
    private int _maxConcurrency = maxConcurrency;
    private int _active;
    private int _activeBackground;
    private const int ManualAntigravityLimit = 2;
    private int _activeAntigravity;
    private bool _exclusiveAntigravity;
    private bool _stopped;
    private int _networkGeneration;
    internal int NetworkGeneration => _networkGeneration;
    internal bool IsOffline { get; private set; }
    internal bool IsPaused(RefreshKey key) =>
        IsOffline && _jobs.TryGetValue(key, out var job) && job.Pending != null;

#if WINDOWS_PROJECTS
    // A terminal exit must not coalesce with a request that already chose the
    // restricted path. A queued job can still use the full profile when it runs.
    internal async Task<bool> WaitForRunningAsync(RefreshKey key)
    {
        if (!_jobs.TryGetValue(key, out var job) || job.Pending != null) return false;
        int runs = job.Runs;
        await job.Completion.Task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        // A retry started after the terminal released its lock already made a full read.
        return job.Runs > runs && job.Completion.Task.IsCompletedSuccessfully;
    }
#endif

    internal void SetOffline(bool offline)
    {
        if (_stopped || IsOffline == offline) return;
        IsOffline = offline;
        if (offline) _networkGeneration++;
        foreach (var job in _jobs.Values.Where(j => j.Pending != null).ToArray())
            job.Request.OnPhaseChanged(offline ? RefreshPhase.Paused : RefreshPhase.Queued, null);
        if (!offline) Pump();
    }

    internal event Action<AiProvider>? ProviderIdle;

    internal void SetMaxConcurrency(int value)
    {
        _maxConcurrency = value;
        Pump();
    }

    // Mac full refreshes arrive grouped by provider. With two slots, start
    // the second agy read about half a cycle later using short Codex reads.
    // Leave enough Codex work to fill the first slot when it finishes early.
    internal void OrderFullRefresh<T>((AiProvider Provider, T Account)[] batch, RefreshPriority priority,
        Func<T, bool>? hasCliWindow = null)
    {
        if (priority != RefreshPriority.Manual || batch.Length < 2) return;
        if (!limitAntigravity)
        {
            if (hasCliWindow != null && Array.Exists(batch, item => hasCliWindow(item.Account)))
                OrderWindowsBatch(batch, hasCliWindow);
            return;
        }
        if (_maxConcurrency != 2) return;

        int firstCodex = Array.FindIndex(batch, item => item.Provider == AiProvider.Codex);
        if (firstCodex < 2)
            return;

        const int maxLeadReads = 2;
        int lead = Math.Min(maxLeadReads, (batch.Length - firstCodex) / 2);
        for (int i = 0; i < lead; i++)
        {
            var next = batch[firstCodex + i];
            Array.Copy(batch, 1 + i, batch, 2 + i, firstCodex - 1);
            batch[1 + i] = next;
        }
    }

    private void OrderWindowsBatch<T>((AiProvider Provider, T Account)[] batch, Func<T, bool> hasCliWindow)
    {
        // Start long agy reads first. Interleave Codex launches with shorter
        // Google requests so the final wave isn't all CLI processes.
        var google = new Queue<(AiProvider Provider, T Account)>();
        var codex = new Queue<(AiProvider Provider, T Account)>();
        var other = new List<(AiProvider Provider, T Account)>();
        int next = 0;
        foreach (var item in batch)
        {
            if (hasCliWindow(item.Account)) batch[next++] = item;
            else if (item.Provider == AiProvider.Antigravity) google.Enqueue(item);
            else if (item.Provider == AiProvider.Codex) codex.Enqueue(item);
            else other.Add(item);
        }
        int launches = Math.Max(1, _maxConcurrency - 2);
        while (codex.Count > 0 || google.Count > 0)
        {
            for (int i = 0; i < launches && codex.Count > 0; i++) batch[next++] = codex.Dequeue();
            if (google.Count > 0) batch[next++] = google.Dequeue();
        }
        other.CopyTo(batch, next);
    }

    internal bool IsExclusive(RefreshKey key) =>
        _exclusive.ContainsKey(key) || _exclusive.ContainsKey(new(key.Provider, null));

    internal Task Enqueue(RefreshRequest request, RefreshPriority priority)
    {
        if (_stopped || IsExclusive(request.Key))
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
        request.OnPhaseChanged(IsOffline ? RefreshPhase.Paused : RefreshPhase.Queued, null);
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

    // Only verified, separate homes may overlap. Keep automatic and shared-home
    // reads exclusive, and let other providers bypass blocked agy work.
    private LinkedListNode<Job>? NextReady(LinkedList<Job> queue)
    {
        var node = queue.First;
        while (limitAntigravity && _activeAntigravity > 0 &&
               node?.Value.Request.Key.Provider == AiProvider.Antigravity &&
               (_exclusiveAntigravity || !node.Value.CanOverlap || _activeAntigravity >= ManualAntigravityLimit))
            node = node.Next;
        return node;
    }

    private void Pump()
    {
        // Refreshes requested by the user take the next free slot. Automatic work
        // is staggered to keep CLI startup and quota rendering from spiking together.
        while (!_stopped && !IsOffline && _active < _maxConcurrency &&
               (NextReady(_manual) ?? (_activeBackground == 0 ? NextReady(_background) : null)) is { } node)
        {
            node.List!.Remove(node);
            var job = node.Value;
            job.Pending = null;
            job.StartedInBackground = job.Priority == RefreshPriority.Background;
            _active++;
            if (limitAntigravity && job.Request.Key.Provider == AiProvider.Antigravity)
            {
                _activeAntigravity++;
                _exclusiveAntigravity = !job.CanOverlap;
            }
            if (job.StartedInBackground)
                _activeBackground++;
            _ = RunAsync(job);
        }
    }

    private async Task RunAsync(Job job)
    {
#if WINDOWS_PROJECTS
        job.Runs++;
#endif
        int generation = _networkGeneration;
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
            if (IsOffline) return;
            request.OnPhaseChanged(RefreshPhase.Running, null);
            try
            {
                succeeded = await ExecuteWithRetryAsync(request, generation, token);
            }
            catch (Exception ex) when (!IsOffline && !token.IsCancellationRequested && request.RecoverAsync is not null)
            {
                if (!await request.RecoverAsync(ex, token))
                    throw;
                succeeded = await ExecuteWithRetryAsync(request with { Attempts = 1 }, generation, token);
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            _active--;
            if (limitAntigravity && job.Request.Key.Provider == AiProvider.Antigravity && --_activeAntigravity == 0)
                _exclusiveAntigravity = false;
            if (job.StartedInBackground)
                _activeBackground--;
            // Keep the same completion and account key across an outage. A successful
            // in-flight result wins even when the network changed while awaiting it.
            if (!succeeded && !token.IsCancellationRequested && !_stopped &&
                (failure is null || (generation != _networkGeneration && CanRetry(request, failure))))
            {
                job.Pending = (job.Priority == RefreshPriority.Manual ? _manual : _background).AddFirst(job);
                request.OnPhaseChanged(IsOffline ? RefreshPhase.Paused : RefreshPhase.Queued, null);
            }
            else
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

    private static bool CanRetry(RefreshRequest request, Exception error) =>
        error is not UnauthorizedAccessException &&
        error is not HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } &&
        (request.ShouldRetry?.Invoke(error) ?? true);

    private async Task<bool> ExecuteWithRetryAsync(RefreshRequest request, int generation, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (IsOffline || generation != _networkGeneration) return false;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(request.Timeout);
            try
            {
                await request.ExecuteAsync(deadline.Token);
                return true;
            }
            catch (Exception ex) when (!token.IsCancellationRequested && CanRetry(request, ex))
            {
                if (generation != _networkGeneration) return false;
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
