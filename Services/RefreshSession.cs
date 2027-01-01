using System.Runtime.CompilerServices;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

// Select the probe on the dispatcher at the start of each attempt. Only the
// worker evaluates Value. A late result from an old connection stays isolated.
internal sealed class SharedLoginBatch(RefreshCoordinator queue, Func<Task<string?>> probe)
{
    private int _generation;
    private Lazy<Task<string?>>? _current;

    internal Lazy<Task<string?>> Current
    {
        get
        {
            if (_current == null || _generation != queue.NetworkGeneration)
            {
                _generation = queue.NetworkGeneration;
                _current = new(probe);
            }
            return _current;
        }
    }
}

internal interface IRefreshProviders
{
    Task<bool> LoadAsync();
    Task SaveAsync(AiProvider provider);
    Task StopReuseAsync();
    Func<Task<string?>>? SharedLoginProbe { get; }
    RefreshRequest Create(RefreshKey key, IRefreshableAccount account, Action<RefreshPhase, Exception?> update,
        SharedLoginBatch? batchLogin, bool reuseServer);
}

internal interface IRefreshNetwork
{
    void Start(Action<bool> offlineChanged);
    Task CheckAsync();
    void Stop();
}

// One session per window. The dispatcher serializes queue changes, snapshot
// invalidation, deadline scheduling and writes to the observable accounts.
internal sealed class RefreshSession
{
    private readonly AccountDirectory _directory;
    private readonly ProviderSnapshots _snapshots;
    private readonly IRefreshProviders _providers;
    private readonly RefreshCoordinator _queue;
    private readonly RefreshSaves _saves;
    private readonly RefreshSchedule _schedule;
    private readonly Func<DateTime> _now;
    private sealed record Attempt(DateTime At);
    private readonly ConditionalWeakTable<IRefreshableAccount, Attempt> _deferred = new();
    private readonly ResetRefreshSchedule? _resets;
    private IRefreshNetwork? _network;
    private TimeSpan? _interval;
    private Task? _load;
    private TaskCompletionSource? _stopped;

    internal RefreshSession(AccountDirectory directory, ProviderSnapshots snapshots, IRefreshProviders providers,
        int concurrency, bool menuBar = false, Func<IReadOnlyList<ProviderAccount>>? resetAccounts = null,
        Func<DateTime>? now = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _directory = directory;
        Operations = new(this, directory);
        _snapshots = snapshots;
        _providers = providers;
        _queue = new(concurrency, limitAntigravity: menuBar);
        _saves = new(providers.SaveAsync, OnSaveFailureChanged);
        _queue.ProviderIdle += _saves.Request;
        _now = now ?? (() => DateTime.Now);
        _schedule = new(token => RefreshAllAsync(RefreshPriority.Background, scheduleToken: token), delay, NextDelay);
        if (menuBar && resetAccounts != null)
            _resets = new(directory, resetAccounts, (provider, account) =>
                _ = RefreshAsync(provider, account, RefreshPriority.Background));
    }

    internal bool Loaded { get; private set; }
    internal bool ProjectsLoaded { get; private set; }
    internal bool Stopping => _stopped != null;
    internal bool IsOffline => _queue.IsOffline;
#if WINDOWS_PROJECTS
    internal Task<bool> WaitForRunningRefreshAsync(RefreshKey key) => _queue.WaitForRunningAsync(key);
#endif
    internal bool IsPaused(RefreshKey key) => _queue.IsPaused(key);
    internal void SetMaxConcurrency(int value) => _queue.SetMaxConcurrency(value);
    internal Task RunExclusiveAsync(RefreshKey key, Func<Task> action)
    {
#if MAC_PERSONAL || WINDOWS_PROJECTS
        foreach (var check in _checking)
            if (check.Key.Provider == key.Provider && (key.AccountId == null || check.Key == key))
                check.Cancelled = true;
#endif
        return Stopping ? Task.FromCanceled(new CancellationToken(true)) : _queue.RunExclusiveAsync(key, action);
    }
    internal event Action<bool>? OfflineChanged;
    internal event Action<AiProvider, IRefreshableAccount, bool>? PhaseChanged;
    internal event Action? Updated;
    internal event Action? Invalidated;
    internal event Action<AiProvider>? SaveFailed;

    internal Task StartAsync(Func<Task> cleanup, IRefreshNetwork network) =>
        Stopping ? Task.CompletedTask : _load ??= LoadAsync(cleanup, network);

    private async Task LoadAsync(Func<Task> cleanup, IRefreshNetwork network)
    {
        await cleanup();
        if (Stopping) return;
        ProjectsLoaded = await _providers.LoadAsync();
        if (Stopping) return;
        await _directory.StartSourcesAsync(account =>
        {
            if (Stopping) return;
            _snapshots.Invalidate(account);
            if (Loaded) Invalidated?.Invoke();
        });
        if (Stopping) return;
        _network = network;
        _network.Start(SetOffline);
        Loaded = true;
    }

    private void SetOffline(bool offline)
    {
        if (Stopping) return;
        _queue.SetOffline(offline);
        // A paused provider may not become idle for hours.
        if (offline) _saves.RequestAll();
        OfflineChanged?.Invoke(offline);
    }

    internal void Configure(bool enabled, int minutes, bool immediate = false)
    {
        if (!Loaded || Stopping) return;
        _interval = enabled ? TimeSpan.FromMinutes(Math.Max(1, minutes)) : null;
        _schedule.Set(_interval, immediate);
        if (enabled) _resets?.Start();
        else
        {
            _ = _resets?.StopAsync();
            CancelBackground();
        }
    }

    internal void OnWindowVisibilityChanged()
    {
        if (Stopping) return;
        // Both the Windows tray and Catalyst menu bar stay live. Only the
        // viewport suspends rendering. Keep scheduled deadlines and in-flight reads.
        _ = _network?.CheckAsync();
    }

    private void CancelBackground()
    {
#if MAC_PERSONAL || WINDOWS_PROJECTS
        foreach (var check in _checking)
            if (check.Priority == RefreshPriority.Background) check.Cancelled = true;
#endif
        _queue.CancelBackground();
    }

    private DateTime? LastPoll(IRefreshableAccount account) =>
        _deferred.TryGetValue(account, out var attempt) && !(account.last_updated > attempt.At)
            ? attempt.At : account.last_updated;

    private TimeSpan NextDelay(TimeSpan interval)
    {
        var cutoff = _now() - interval;
        var wait = interval;
        foreach (var (_, account) in _directory.RefreshableAccounts())
        {
            var remaining = LastPoll(account) - cutoff ?? TimeSpan.Zero;
            if (remaining < wait) wait = remaining;
        }
        // A deadline can pass during another read. Coalesce adjacent deadlines
        // and avoid spinning when the system timer wakes slightly early.
        return wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait;
    }

#if MAC_PERSONAL || WINDOWS_PROJECTS
    // A check is not yet a queue job. Invalidate it even if an exclusive
    // login/removal finishes before the dispatcher receives the result.
    private sealed class Check(RefreshKey key, IRefreshableAccount row, RefreshPriority priority)
    {
        internal readonly RefreshKey Key = key;
        internal readonly RefreshPriority Priority = priority;
        internal readonly TerminalProtection.Profile Profile = TerminalProtection.Profile.Capture(row);
        private readonly string? _email = Email(row);
        internal bool Cancelled;
        internal bool Busy;
#if WINDOWS_PROJECTS
        internal bool PrivateAgy;
        // API cards never access the terminal home. Codex chooses a read-only
        // request on the worker. Only agy without a Google login needs the CLI.
        internal readonly bool NeedsIdle = row is CloudAccount { HasGoogleLogin: false };
#endif
        internal bool Matches(IRefreshableAccount current) => !Cancelled && Key.AccountId == current.id &&
            Profile == TerminalProtection.Profile.Capture(current) && _email == Email(current);

        private static string? Email(IRefreshableAccount account) => account switch
        {
            CodexAccount codex => codex.email,
            CloudAccount cloud => cloud.email,
            _ => null
        };
    }

    private readonly List<Check> _checking = [];

    private Task StartChecks(Check[] checks)
    {
        foreach (var check in checks)
            check.Cancelled = _queue.IsExclusive(check.Key);
        _checking.AddRange(checks);
#if WINDOWS_PROJECTS
        if (checks.Length == 1 && !checks[0].NeedsIdle) return Task.CompletedTask;
#endif
        // A single worker keeps full refresh order independent of disk timing.
        return Task.Run(() =>
        {
            foreach (var check in checks)
            {
#if WINDOWS_PROJECTS
                check.Busy = check.NeedsIdle && check.Profile.IsBusy();
                // Only a scheduling hint. Never use this to select a profile
                // or skip the worker's identity checks before and after usage.
                if (checks.Length > 1 && !check.Busy && check.Profile.Agy is { } id)
                    check.PrivateAgy = AntigravityProfiles.Current.HasPrivateProfile(id);
#else
                check.Busy = check.Profile.IsBusy();
#endif
            }
        });
    }
#endif

    internal async Task RefreshAllAsync(RefreshPriority priority, AiProvider? only = null,
        CancellationToken scheduleToken = default, RefreshTrace trace = default)
    {
        if (!Loaded || Stopping) return;
        if (priority == RefreshPriority.Background && _interval == null) return;
#if WINDOWS
        if (trace.Id == 0) trace = RefreshTrace.Start(priority == RefreshPriority.Background
            ? RefreshSource.Scheduled : RefreshSource.Unspecified);
#endif
        if (_network != null) await _network.CheckAsync();
        if (Stopping || scheduleToken.IsCancellationRequested) return;
        DateTime? staleBefore = null;
        if (priority == RefreshPriority.Background)
        {
            if (_interval is not { } interval) return;
            staleBefore = _now() - interval;
        }
        var accounts = _directory.RefreshBatch(staleBefore, LastPoll);
        if (only is { } service) accounts = accounts.Where(a => a.Provider == service).ToArray();
        if (accounts.Length == 0) return;
#if WINDOWS
        SessionLog.Record(priority == RefreshPriority.Manual ? SessionEvent.RefreshManual : SessionEvent.RefreshScheduled,
            trace: trace);
#endif
        // Only the temporary batch is reordered. A previous CLI window predicts
        // a longer read, but never identifies the currently signed-in user.
        _queue.OrderFullRefresh(accounts, priority, static account => account is CloudAccount cloud &&
            cloud.quotas.Any(static q => q.ModelId == "agy-gemini" && q.CachedUntil == null &&
                q.WindowDurationSeconds is QuotaWindows.FiveHourWindow or QuotaWindows.WeeklyWindow));
#if MAC_PERSONAL || WINDOWS_PROJECTS
        var checks = accounts.Select(a => new Check(new(a.Provider, a.Account.id), a.Account, priority)).ToArray();
        try { await StartChecks(checks); }
        finally { foreach (var check in checks) _checking.Remove(check); }
        if (Stopping) return;
#endif
        var login = _providers.SharedLoginProbe is { } probe && HasMultipleSharedCandidates()
            ? new SharedLoginBatch(_queue, probe) : null;
        var tasks = new List<Task<RefreshOutcome>>(accounts.Length);
        for (int i = 0; i < accounts.Length; i++)
        {
            var (provider, account) = accounts[i];
#if MAC_PERSONAL || WINDOWS_PROJECTS
            if (checks[i].Busy || !checks[i].Matches(account)) continue;
#endif
            if (!CanRefresh(provider, account)) continue;
            tasks.Add(EnqueueAsync(provider, account, priority, false, login, trace));
        }
        var results = await Task.WhenAll(tasks);
        if (staleBefore is { } cutoff && !scheduleToken.IsCancellationRequested)
        {
            // Failed, busy and metadata-only reads can leave the cache stale.
            // Don't retry those rows whenever a different account becomes due.
            var attempt = new Attempt(_now());
            foreach (var (_, account) in accounts)
                if (!(account.last_updated > cutoff)) _deferred.AddOrUpdate(account, attempt);
        }
#if WINDOWS
#if WINDOWS_PROJECTS
        int busy = checks.Count(static check => check.Busy);
#else
        const int busy = 0;
#endif
        SessionLog.RecordRefreshBatch(accounts.Length, results, busy, trace);
#endif

        bool HasMultipleSharedCandidates()
        {
            int count = 0;
            for (int i = 0; i < accounts.Length; i++)
            {
                if (accounts[i].Account is not CloudAccount cloud || string.IsNullOrWhiteSpace(cloud.email)) continue;
#if WINDOWS_PROJECTS
                if (checks[i].Busy || checks[i].PrivateAgy || !checks[i].Matches(cloud)) continue;
#endif
                if (++count == 2) return true;
            }
            return false;
        }
    }

    internal async Task<bool> RefreshAfterTerminalAsync(AiProvider provider, IRefreshableAccount account,
        Func<Task<bool>> stillCurrent)
    {
#if WINDOWS_PROJECTS
        if (!Stopping && provider is (AiProvider.Codex or AiProvider.Antigravity) &&
            await WaitForRunningRefreshAsync(new(provider, account.id)))
            return !Stopping && await stillCurrent();
#endif
        if (Stopping || !await stillCurrent()) return false;
        // Manual work survives disabled polling. The account queue pauses it
        // offline and cancels it automatically on replacement, removal or shutdown.
        return await RefreshAsync(provider, account, RefreshPriority.Manual,
            trace: RefreshTrace.Start(RefreshSource.TerminalExit));
    }

    internal async Task<bool> RefreshAsync(AiProvider provider, IRefreshableAccount account, RefreshPriority priority,
        bool reuseServer = false, Func<Task, Task>? feedback = null, Func<Task>? showBusy = null, RefreshTrace trace = default)
    {
#if WINDOWS
        if (trace.Id == 0) trace = RefreshTrace.Start(priority == RefreshPriority.Background
            ? RefreshSource.ResetTimer : RefreshSource.Unspecified);
#endif
        var result = RefreshOutcome.Failed;
        try
        {
            result = await RefreshSingleAsync(provider, account, priority, reuseServer, feedback);
        }
        catch (OperationCanceledException)
        {
            result = RefreshOutcome.Canceled;
            throw;
        }
        finally
        {
#if WINDOWS
            // Probe failures and busy profiles never enter the queue. Count the request
            // once, excluding any time the user spends reading the busy dialog.
            SessionLog.Record(SessionEvent.RefreshSingle, provider: provider, trace: trace, outcome: result);
#endif
        }
        if (result == RefreshOutcome.Busy && showBusy != null) await showBusy();
        return result == RefreshOutcome.Success;
    }

    private async Task<RefreshOutcome> RefreshSingleAsync(AiProvider provider, IRefreshableAccount account,
        RefreshPriority priority, bool reuseServer, Func<Task, Task>? feedback)
    {
        if (!CanRefresh(provider, account)) return RefreshOutcome.Skipped;
#if MAC_PERSONAL || WINDOWS_PROJECTS
        var check = new Check(new(provider, account.id), account, priority);
        if (check.Profile != default)
        {
            try
            {
                var probe = StartChecks([check]);
                if (feedback != null) await feedback(probe);
                await probe;
            }
            finally { _checking.Remove(check); }
            if (!check.Matches(account) || !CanRefresh(provider, account)) return RefreshOutcome.Skipped;
            if (check.Busy) return RefreshOutcome.Busy;
        }
#endif
        return await EnqueueAsync(provider, account, priority, reuseServer, null);
    }

    private bool CanRefresh(AiProvider provider, IRefreshableAccount account) =>
        Loaded && !Stopping && !account.HasCredentialConflict && _directory.Registry.CanRefresh(provider) &&
        ReferenceEquals(_directory.Find(provider, account.id), account);

    private async Task<RefreshOutcome> EnqueueAsync(AiProvider provider, IRefreshableAccount account, RefreshPriority priority,
        bool reuseServer, SharedLoginBatch? batchLogin, RefreshTrace batch = default)
    {
        var key = new RefreshKey(provider, account.id);
        RefreshOutcome result;
        try
        {
            await _queue.Enqueue(_providers.Create(key, account, Update, batchLogin, reuseServer), priority);
            result = RefreshOutcome.Success;
        }
#if WINDOWS_PROJECTS
        catch (TerminalBusyException) { result = RefreshOutcome.Busy; }
#endif
        catch (OperationCanceledException) { result = RefreshOutcome.Canceled; }
        catch (Exception ex)
        {
            Log.Error($"Refresh failed for {provider}", ex);
            result = RefreshOutcome.Failed;
        }
#if WINDOWS
        // For an interactive batch, measure each completion from the same input.
        // Scheduled polling only needs the summary to keep the session log small.
        if (batch.Id != 0 && priority == RefreshPriority.Manual)
            SessionLog.Record(SessionEvent.RefreshItem, provider: provider, trace: batch, outcome: result);
#endif
        return result;

        void Update(RefreshPhase phase, Exception? error)
        {
            account.IsRefreshQueued = phase == RefreshPhase.Queued;
            account.IsRefreshing = phase == RefreshPhase.Running;
            if (!ReferenceEquals(_directory.Find(provider, key.AccountId!), account)) return;

            if (phase == RefreshPhase.Idle)
            {
                if (error is not OperationCanceledException)
                {
                    account.HasError = error != null;
                    account.LastErrorMessage = account switch
                    {
                        CloudAccount or CodexAccount => RefreshFailure.MessageKey(error, account is CodexAccount),
                        ApiProjectAccount when error is not null and not UnauthorizedAccessException
                            => LocalizationManager.Text("api_projects.refresh_error"),
                        _ => error?.Message ?? string.Empty
                    };
                }
                _snapshots.Invalidate(account);
                _resets?.Wake();
                if (error == null)
                {
                    _saves.MarkChanged(provider);
                    if (IsOffline) _saves.Request(provider);
                }
            }
            if (Stopping) return;
            PhaseChanged?.Invoke(provider, account,
                phase is RefreshPhase.Paused or RefreshPhase.Queued || error is OperationCanceledException);
            if (phase != RefreshPhase.Idle) return;
            if (error == null) Updated?.Invoke();
            else Invalidated?.Invoke();
        }
    }

    private void OnSaveFailureChanged(AiProvider store, bool failed)
    {
        if (Stopping) return;
        if (store is AiProvider.OpenAiApi or AiProvider.GeminiApi)
        {
            // Both API providers share the same file.
            for (int i = 0; i < _directory.Count; i++)
            {
                if (_directory[i] is not ApiProjectAccount account) continue;
                account.SaveFailed = failed;
                _snapshots.Invalidate(account);
            }
            Invalidated?.Invoke();
        }
        else if (failed) SaveFailed?.Invoke(store);
    }

    internal AccountOperations Operations { get; }

    internal bool FinalSaveSucceeded { get; private set; }

    internal Task StopAsync(Func<Task> stopNotifications, Func<Task> flushSettings)
    {
        if (_stopped != null) return _stopped.Task;
        // Publish the shutdown task before invoking any cancellation callbacks.
        _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = StopCoreAsync(_stopped, stopNotifications, flushSettings);
        return _stopped.Task;
    }

    private async Task StopCoreAsync(TaskCompletionSource stopped, Func<Task> stopNotifications, Func<Task> flushSettings)
    {
        try
        {
            await DrainAsync(stopNotifications, flushSettings);
            stopped.SetResult();
        }
        catch (Exception ex) { stopped.SetException(ex); }
        finally
        {
            _queue.ProviderIdle -= _saves.Request;
            OfflineChanged = null;
            PhaseChanged = null;
            Invalidated = Updated = null;
            SaveFailed = null;
        }
    }

    private async Task DrainAsync(Func<Task> stopNotifications, Func<Task> flushSettings)
    {
        var schedule = _schedule.StopAsync();
        var resets = _resets?.StopAsync() ?? Task.CompletedTask;
        _network?.Stop();
        _network = null;
        _directory.CancelSourceStartup();
        var operations = Operations.StopAsync();
        var jobs = _queue.StopAsync();
        try
        {
            await Task.WhenAll(schedule, resets, jobs, operations,
                _load ?? Task.CompletedTask, _providers.StopReuseAsync(), stopNotifications());
        }
        finally
        {
            await _directory.StopSourcesAsync();
            FinalSaveSucceeded = await _saves.DrainAsync();
            if (!FinalSaveSucceeded) Log.Error("Account changes were not saved before shutdown.");
            await flushSettings();
        }
    }
}
