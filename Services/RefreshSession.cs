using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

internal interface IRefreshProviders
{
    Task<bool> LoadAsync();
    Task SaveAsync(AiProvider provider);
    Task StopReuseAsync();
    Lazy<Task<string?>>? BatchLogin((AiProvider Provider, IRefreshableAccount Account)[] accounts);
    RefreshRequest Create(RefreshKey key, IRefreshableAccount account, Action<RefreshPhase, Exception?> update,
        Lazy<Task<string?>>? batchLogin, bool reuseServer);
}

internal interface IRefreshNetwork
{
    void Start(Action<bool> offlineChanged);
    void Check();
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
    private readonly ResetRefreshSchedule? _resets;
    private IRefreshNetwork? _network;
    private TimeSpan? _interval;
    private readonly bool _menuBar;
    private bool _hidden;
    private Task? _load;
    private TaskCompletionSource? _stopped;

    internal RefreshSession(AccountDirectory directory, ProviderSnapshots snapshots, IRefreshProviders providers,
        int concurrency, bool menuBar = false, Func<IReadOnlyList<ProviderAccount>>? resetAccounts = null)
    {
        _directory = directory;
        Operations = new(this, directory);
        _snapshots = snapshots;
        _providers = providers;
        _menuBar = menuBar;
        _queue = new(concurrency, limitAntigravity: menuBar);
        _saves = new(providers.SaveAsync, OnSaveFailed);
        _queue.ProviderIdle += _saves.Request;
        _schedule = new(() => RefreshAllAsync(RefreshPriority.Background));
        if (menuBar && resetAccounts != null)
            _resets = new(directory, resetAccounts, (provider, account) =>
                _ = RefreshAsync(provider, account, RefreshPriority.Background));
    }

    internal bool Loaded { get; private set; }
    internal bool ProjectsLoaded { get; private set; }
    internal bool Stopping => _stopped != null;
    internal bool IsOffline => _queue.IsOffline;
    internal bool IsPaused(RefreshKey key) => _queue.IsPaused(key);
    internal void SetMaxConcurrency(int value) => _queue.SetMaxConcurrency(value);
    internal Task RunExclusiveAsync(RefreshKey key, Func<Task> action) =>
        Stopping ? Task.FromCanceled(new CancellationToken(true)) : _queue.RunExclusiveAsync(key, action);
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
            _queue.CancelBackground();
        }
    }

    internal void SetWindowHidden(bool hidden)
    {
        if (Stopping) return;
        _network?.Check();
        // Catalyst hides the window while the menu bar remains a live client.
        if (_menuBar || hidden == _hidden) return;
        _hidden = hidden;
        if (hidden) _queue.CancelBackground();
        else if (_interval != null) _ = RefreshAllAsync(RefreshPriority.Background);
    }

    internal async Task RefreshAllAsync(RefreshPriority priority)
    {
        if (!Loaded || Stopping) return;
        DateTime? staleBefore = null;
        if (priority == RefreshPriority.Background)
        {
            if (_hidden || _interval is not { } interval) return;
            staleBefore = DateTime.Now - interval;
        }
        _network?.Check();
        var accounts = _directory.RefreshBatch(staleBefore);
        if (accounts.Length == 0) return;
#if WINDOWS
        SessionLog.Record(priority == RefreshPriority.Manual ? SessionEvent.RefreshManual : SessionEvent.RefreshScheduled);
#endif
        _queue.OrderFullRefresh(accounts, priority);
        var login = _providers.BatchLogin(accounts);
        var tasks = new Task<bool>[accounts.Length];
        for (int i = 0; i < accounts.Length; i++)
            tasks[i] = RefreshAsync(accounts[i].Provider, accounts[i].Account, priority, batchLogin: login);
        var results = await Task.WhenAll(tasks);
#if WINDOWS
        int completed = results.Count(ok => ok);
        SessionLog.Record(completed == results.Length ? SessionEvent.RefreshFinished : SessionEvent.RefreshPartial,
            total: results.Length, completed: completed);
#endif
    }

    internal async Task<bool> RefreshAsync(AiProvider provider, IRefreshableAccount account, RefreshPriority priority,
        bool reuseServer = false, Lazy<Task<string?>>? batchLogin = null)
    {
        if (!Loaded || Stopping || !_directory.Registry.CanRefresh(provider) ||
            !ReferenceEquals(_directory.Find(provider, account.id), account)) return false;
        var key = new RefreshKey(provider, account.id);
        try
        {
            await _queue.Enqueue(_providers.Create(key, account, Update, batchLogin, reuseServer), priority);
            return true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error($"Refresh failed for {provider}", ex); }
        return false;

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
                    account.LastErrorMessage = account is ApiProjectAccount && error is not null and not UnauthorizedAccessException
                        ? LocalizationManager.Text("api_projects.refresh_error") : error?.Message ?? string.Empty;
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

    private void OnSaveFailed(AiProvider store)
    {
        if (Stopping) return;
        if (store is AiProvider.OpenAiApi or AiProvider.GeminiApi)
        {
            // Both API providers share the same file.
            for (int i = 0; i < _directory.Count; i++)
            {
                if (_directory[i] is not ApiProjectAccount { HasError: false } account) continue;
                account.HasError = true;
                account.LastErrorMessage = LocalizationManager.Text("api_projects.save_error");
                _snapshots.Invalidate(account);
            }
            Invalidated?.Invoke();
        }
        else SaveFailed?.Invoke(store);
    }

    internal AccountOperations Operations { get; }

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
            if (!await _saves.DrainAsync()) Log.Error("Account changes were not saved before shutdown.");
            await flushSettings();
        }
    }
}
