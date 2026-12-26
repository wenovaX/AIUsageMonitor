using AIUsageMonitor.Models;
using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
    private readonly HashSet<AiProvider> _dirtyRefreshProviders = [];
    private readonly Dictionary<AiProvider, Task> _pendingRefreshSaves = new();
    private bool _accountsLoaded;
    private Task? _loadAccountsTask;
    private Task? _stopRefreshTask;

    private async void OnInitialLoad(object? sender, EventArgs e)
    {
        Loaded -= OnInitialLoad;
        try
        {
            _loadAccountsTask = RetryAccountCleanupAsync();
            await _loadAccountsTask;
            if (_isShuttingDown) return;
            var loads = new List<Task> { _codexAccountManager.LoadAccountsAsync() };
            if (ProviderAvailability.Antigravity) loads.Add(_accountManager.LoadAccountsAsync());
            if (ProviderAvailability.OpenAiApi || ProviderAvailability.GeminiApi) loads.Add(LoadApiProjectsAsync());
            _loadAccountsTask = Task.WhenAll(loads);
            await _loadAccountsTask;
            if (_isShuttingDown)
                return;

            _accountsLoaded = true;
            StartNetworkWatcher();
#if MACCATALYST
            InstallMenuBar();
#endif
            UpdateDisplayIndices();
            UpdateCodexDisplayIndices();
            RenderWorkspaceOverview();
#if MACCATALYST
            EnableLazySettings();
#endif
            UpdateRefreshSchedule(immediate: true);
        }
        catch (Exception ex)
        {
            Log.Error("Unable to initialize account refresh", ex);
        }
    }

    private void OnPlatformWindowVisibilityChanged(object? sender, EventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_isShuttingDown)
                return;

            bool wasHidden = _isMinimizedToTray;
            _network?.Check();
            _isMinimizedToTray = !_platformManager.Current.IsWindowVisible;
#if WINDOWS
            if (_tabContentCache.TryGetValue("Workspace", out var view) && view is Views.WorkspaceHomeView home)
                home.SetWindowHidden(_isMinimizedToTray);
#endif
            if (_isMinimizedToTray)
                _refreshCoordinator.CancelBackground();
            else if (wasHidden && _accountsLoaded && NotificationSettings.EnableBackgroundRefresh)
                _ = RefreshAllAsync(RefreshPriority.Background);
        });
    }

    private RefreshSchedule? _schedule;
#if MACCATALYST
    private CancellationTokenSource? _resetRefreshCts;
#endif

    private void UpdateRefreshSchedule(bool immediate = false)
    {
        bool enabled = !_isShuttingDown && NotificationSettings.EnableBackgroundRefresh;
        _schedule ??= new RefreshSchedule(() => _isMinimizedToTray
            ? Task.CompletedTask : RefreshAllAsync(RefreshPriority.Background));
        _schedule.Set(enabled ? RefreshInterval : null, immediate);
#if MACCATALYST
        // Quota resets are independent of changes to the polling interval.
        if (!enabled)
        {
            _resetRefreshCts?.Cancel();
            _resetRefreshCts?.Dispose();
            _resetRefreshCts = null;
        }
        else if (_resetRefreshCts == null && !DocumentationPreview.Enabled)
        {
            _resetRefreshCts = new CancellationTokenSource();
            _ = RunResetRefreshLoopAsync(_resetRefreshCts.Token);
        }
#endif
    }

    private TimeSpan RefreshInterval => TimeSpan.FromMinutes(Math.Max(1, NotificationSettings.RefreshIntervalMinutes));

    private async Task RefreshAllAsync(RefreshPriority priority)
    {
        if (!_accountsLoaded || _isShuttingDown)
            return;

        _network?.Check();
        DateTime staleBefore = DateTime.Now - RefreshInterval;
        var accounts = Accounts.Select(account => (Provider: AiProvider.Antigravity, Account: (IRefreshableAccount)account))
            .Concat(CodexAccounts.Select(account => (Provider: AiProvider.Codex, Account: (IRefreshableAccount)account)))
            .Concat(_apiProjects.Accounts.Select(account => (account.Provider, Account: (IRefreshableAccount)account)))
            .Where(item => ProviderAvailability.Supports(item.Provider))
            .Where(item => priority == RefreshPriority.Manual ||
                item.Account.last_updated is null || item.Account.last_updated <= staleBefore)
            .ToArray();

        if (accounts.Length == 0) return;
#if WINDOWS
        SessionLog.Record(priority == RefreshPriority.Manual ? SessionEvent.RefreshManual : SessionEvent.RefreshScheduled);
#endif
        _refreshCoordinator.OrderFullRefresh(accounts, priority);
        // Start one CLI status check only when the first eligible job actually runs.
        var batchLogin = accounts.Any(item => item.Provider == AiProvider.Antigravity
#if MACCATALYST
            && !AntigravityProfiles.Current.IsLinked(item.Account.id)
#endif
        )
            ? new Lazy<Task<string?>>(AntigravityCliStatus.ReadLoginStatusAsync) : null;
        var results = await Task.WhenAll(accounts.Select(item => RefreshStoredAccountAsync(item.Provider, item.Account, priority, batchLogin)));
#if WINDOWS
        int completed = results.Count(ok => ok);
        SessionLog.Record(completed == results.Length ? SessionEvent.RefreshFinished : SessionEvent.RefreshPartial,
            total: results.Length, completed: completed);
#endif
    }

    private async Task<bool> RefreshStoredAccountAsync(AiProvider provider, IRefreshableAccount account, RefreshPriority priority,
        Lazy<Task<string?>>? batchLogin = null, bool reuseServer = false)
    {
        if (_isShuttingDown)
            return false;
        try
        {
            await _refreshCoordinator.Enqueue(CreateRefreshRequest(provider, account, batchLogin, reuseServer), priority);
            return true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error($"Refresh failed for {provider}", ex);
        }
        return false;
    }

    // The coordinator owns this request after persistence. A paused network
    // must not hold the login dialog or prevent removal of the saved account.
    private void QueueInitialRefresh(AiProvider provider, IRefreshableAccount account) =>
        _ = RefreshStoredAccountAsync(provider, account, RefreshPriority.Manual);

    private static bool IsIsolatedAntigravity(CloudAccount account)
    {
#if MACCATALYST
        return AntigravityProfiles.Current.IsLinked(account.id);
#else
        return false;
#endif
    }

    private RefreshRequest CreateRefreshRequest(AiProvider provider, IRefreshableAccount account,
        Lazy<Task<string?>>? batchLogin = null, bool reuseServer = false)
    {
        var key = new RefreshKey(provider, account.id);
#if WINDOWS
        long started = 0;
#endif
        void Update(RefreshPhase phase, Exception? error)
        {
#if WINDOWS
            if (phase == RefreshPhase.Running) started = Environment.TickCount64;
            else if (started != 0)
            {
                long elapsed = Environment.TickCount64 - started;
                started = 0;
                SessionEvent? outcome = error switch
                {
                    OperationCanceledException => null,
                    null when phase != RefreshPhase.Idle => SessionEvent.RefreshDeferred,
                    null when elapsed >= 5000 => SessionEvent.RefreshSlow,
                    null => null,
                    CodexCliAuthenticationException or UnauthorizedAccessException => SessionEvent.RefreshAuthFailed,
                    HttpRequestException http when IsLegacyCodexAuthError(http) => SessionEvent.RefreshAuthFailed,
                    HttpRequestException { StatusCode: null } => SessionEvent.RefreshTransportFailed,
                    TimeoutException => SessionEvent.RefreshTimeout,
                    _ => SessionEvent.RefreshFailed
                };
                if (outcome.HasValue) SessionLog.Record(outcome.Value, provider: provider, elapsedMs: elapsed);
            }
#endif
            account.IsRefreshQueued = phase == RefreshPhase.Queued;
            account.IsRefreshing = phase == RefreshPhase.Running;
            if (phase == RefreshPhase.Idle && error is not OperationCanceledException)
            {
                account.HasError = error is not null;
                account.LastErrorMessage = account is ApiProjectAccount && error is not null and not UnauthorizedAccessException
                    ? Localization.LocalizationManager.Text("api_projects.refresh_error") : error?.Message ?? string.Empty;
            }

            if (phase == RefreshPhase.Idle) _providerSnapshots.Invalidate(account);
#if MACCATALYST
            // A completed request can introduce a nearer reset than the pending timer.
            if (phase == RefreshPhase.Idle && _resetScheduleChanged.CurrentCount == 0)
                _resetScheduleChanged.Release();
#endif
            if (!ReferenceEquals(FindWorkspaceAccount(provider, account.id), account))
                return;
            UpdateWorkspaceRefreshState(key.Provider, account,
                canceled: phase is RefreshPhase.Paused or RefreshPhase.Queued || error is OperationCanceledException);
            if (phase != RefreshPhase.Idle)
                return;

            if (error is null)
            {
                _dirtyRefreshProviders.Add(provider);
                if (_refreshCoordinator.IsOffline) SaveRefreshedProvider(provider);
                if (!_isShuttingDown)
                    NotifyStatsChanged();
            }
            else
                UpdateWorkspaceOverview();
        }

        return account switch
        {
            CloudAccount cloud => new(key, token => _googleRadar.UpdateAccountDataAsync(cloud, token, batchLogin?.Value),
                3, TimeSpan.FromSeconds(15), Update,
                IsolatedAntigravity: IsIsolatedAntigravity(cloud)),
            CodexAccount codex => new(key, token => UpdateCodexAccountData(codex, token, reuseServer),
                3, TimeSpan.FromSeconds(15), Update, (error, token) => RecoverCodexAsync(codex, error, token),
                error => error is not CodexCliAuthenticationException),
            ApiProjectAccount project => new(key, token => _apiProjects.RefreshAsync(project, token),
                2, TimeSpan.FromSeconds(30), Update),
            _ => throw new ArgumentException("Unknown account provider.", nameof(account))
        };
    }

    private async Task<bool> RecoverCodexAsync(CodexAccount account, Exception error, CancellationToken token)
    {
        if (account.CliProfileId.HasValue || !IsLegacyCodexAuthError(error))
            return false;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var (_, refreshToken, _) = await _tokenStorage.LoadTokensAsync(account.id);
        if (string.IsNullOrEmpty(refreshToken) && !string.IsNullOrEmpty(account.account_id) && account.account_id != account.id)
            (_, refreshToken, _) = await _tokenStorage.LoadTokensAsync(account.account_id);
        if (string.IsNullOrEmpty(refreshToken))
            return false;

        var refreshed = await _openAIAuth.RefreshTokenAsync(refreshToken, deadline.Token);
        deadline.Token.ThrowIfCancellationRequested();
        account.access_token = refreshed.access_token;
        account.refresh_token = string.IsNullOrEmpty(refreshed.refresh_token) ? refreshToken : refreshed.refresh_token;
        await _tokenStorage.SaveTokensAsync(account.id, account.access_token, account.refresh_token, refreshed.expires_in);
        return true;
    }

    private static bool IsLegacyCodexAuthError(Exception error) =>
        error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden };

    private void SaveRefreshedProvider(AiProvider provider)
    {
        if (!_dirtyRefreshProviders.Remove(provider))
            return;

        // The store serializes writes. Keep the latest task so shutdown can drain it.
        _pendingRefreshSaves[provider] = ObserveSaveAsync(provider, provider switch
        {
            AiProvider.Antigravity => _accountManager.SaveAccountsAsync(),
            AiProvider.Codex => _codexAccountManager.SaveAccountsAsync(),
            AiProvider.OpenAiApi or AiProvider.GeminiApi => SaveApiProjectsAsync(),
            _ => Task.CompletedTask
        });
    }

    private async Task ObserveSaveAsync(AiProvider provider, Task save)
    {
        try { await save; }
        catch (Exception ex)
        {
            Log.Error($"Account save failed ({provider}, {ex.GetType().Name})");
            _dirtyRefreshProviders.Add(provider);
            if (!_isShuttingDown)
                await DisplayAlertAsync(provider.Label(), Localization.LocalizationManager.Text("account.save_failed"),
                    Localization.LocalizationManager.Text("common.ok"));
        }
    }

    private async Task LoadApiProjectsAsync()
    {
        try
        {
            await _apiProjects.LoadAsync();
#if WINDOWS
            _apiProjectsLoaded = true;
#endif
        }
        catch (Exception ex) { Log.Error("Unable to load API projects", ex); }
    }

    private Task StopRefreshAsync() => _stopRefreshTask ??= StopRefreshCoreAsync();

    private async Task StopRefreshCoreAsync()
    {
        _isShuttingDown = true;
        StopNetworkWatcher();
        Loaded -= OnInitialLoad;
        _loginCts?.Cancel();
        UpdateRefreshSchedule();
        await _codexCli.SetReuseEnabledAsync(false);
        await _accountDigestCoordinator.StopAsync();

        await _refreshCoordinator.StopAsync();
        if (_loadAccountsTask is not null)
            await _loadAccountsTask;
        await Task.WhenAll(_pendingRefreshSaves.Values);
        var settingsSave = _notificationService.FlushAsync();
        await Task.WhenAll(_workspaceHomeViewModel.PendingViewSave, settingsSave);
        if (!await settingsSave) Log.Error("Settings changes were not saved before shutdown.");
    }
}
