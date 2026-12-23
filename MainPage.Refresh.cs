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
#if MACCATALYST
            _loadAccountsTask = RetryAccountCleanupAsync();
            await _loadAccountsTask;
            if (_isShuttingDown) return;
#endif
            var loads = new List<Task> { _codexAccountManager.LoadAccountsAsync() };
            if (ProviderAvailability.Antigravity) loads.Add(_accountManager.LoadAccountsAsync());
            if (ProviderAvailability.OpenAiApi || ProviderAvailability.GeminiApi) loads.Add(LoadApiProjectsAsync());
            _loadAccountsTask = Task.WhenAll(loads);
            await _loadAccountsTask;
            if (_isShuttingDown)
                return;

            _accountsLoaded = true;
#if MACCATALYST
            InstallMenuBar();
#endif
            UpdateDisplayIndices();
            UpdateCodexDisplayIndices();
            RenderWorkspaceOverview();
#if MACCATALYST
            EnableLazySettings();
#endif
            StartBackgroundRefreshLoop();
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

    private void StartBackgroundRefreshLoop()
    {
        _backgroundRefreshCts?.Cancel();
        _backgroundRefreshCts?.Dispose();
        _backgroundRefreshCts = new CancellationTokenSource();
        _ = RunBackgroundRefreshLoopAsync(_backgroundRefreshCts.Token);
#if MACCATALYST
        if (NotificationSettings.EnableBackgroundRefresh && !DocumentationPreview.Enabled)
            _ = RunResetRefreshLoopAsync(_backgroundRefreshCts.Token);
#endif
    }

    private async Task RunBackgroundRefreshLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                // Start the interval after the initial refresh commits its timestamps.
                // Otherwise the first timer tick can see every account as a few seconds too new.
                if (NotificationSettings.EnableBackgroundRefresh && !_isMinimizedToTray)
                    await RefreshAllAsync(RefreshPriority.Background);
                await Task.Delay(RefreshInterval, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Error("Background refresh stopped", ex);
        }
    }

    private TimeSpan RefreshInterval => TimeSpan.FromMinutes(Math.Max(1, NotificationSettings.RefreshIntervalMinutes));

    private async Task RefreshAllAsync(RefreshPriority priority)
    {
        if (!_accountsLoaded || _isShuttingDown)
            return;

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
        var batchLogin = accounts.Any(item => item.Provider == AiProvider.Antigravity
#if MACCATALYST
            && !AntigravityProfiles.Current.IsLinked(item.Account.id)
#endif
        )
            ? AntigravityCliStatus.ReadLoginStatusAsync() : null;
        await Task.WhenAll(accounts.Select(item => RefreshStoredAccountAsync(item.Provider, item.Account, priority, batchLogin)));
#if WINDOWS
        SessionLog.Record(SessionEvent.RefreshFinished);
#endif
    }

    private async Task RefreshStoredAccountAsync(AiProvider provider, IRefreshableAccount account, RefreshPriority priority, Task<string?>? batchLogin = null, bool reuseServer = false)
    {
        if (_isShuttingDown)
            return;
        try
        {
            await _refreshCoordinator.Enqueue(CreateRefreshRequest(provider, account, stored: true, batchLogin, reuseServer), priority);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error($"Refresh failed for {provider}", ex);
        }
    }

    private async Task RefreshEnrollmentAsync(AiProvider provider, IRefreshableAccount account, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var request = CreateRefreshRequest(provider, account, stored: false);
        using var registration = token.Register(() =>
            MainThread.BeginInvokeOnMainThread(() => _ = _refreshCoordinator.CancelAsync(request.Key)));
        var task = _refreshCoordinator.Enqueue(request, RefreshPriority.Manual);
        if (token.IsCancellationRequested)
            await _refreshCoordinator.CancelAsync(request.Key);
        await task;
    }

    private static bool IsIsolatedAntigravity(CloudAccount account)
    {
#if MACCATALYST
        return AntigravityProfiles.Current.IsLinked(account.id);
#else
        return false;
#endif
    }

    private RefreshRequest CreateRefreshRequest(AiProvider provider, IRefreshableAccount account, bool stored, Task<string?>? batchLogin = null, bool reuseServer = false)
    {
        var key = new RefreshKey(provider, account.id);
        void Update(RefreshPhase phase, Exception? error)
        {
            account.IsRefreshQueued = phase == RefreshPhase.Queued;
            account.IsRefreshing = phase == RefreshPhase.Running;
            if (phase == RefreshPhase.Idle && error is not OperationCanceledException)
            {
                account.HasError = error is not null;
                account.LastErrorMessage = account is ApiProjectAccount && error is not null and not UnauthorizedAccessException
                    ? Localization.LocalizationManager.Text("api_projects.refresh_error") : error?.Message ?? string.Empty;
            }

            if (stored && phase == RefreshPhase.Idle) _providerSnapshots.Invalidate(account);
#if MACCATALYST
            // A completed request can introduce a nearer reset than the pending timer.
            if (phase == RefreshPhase.Idle && _resetScheduleChanged.CurrentCount == 0)
                _resetScheduleChanged.Release();
#endif
            if (!stored || !ReferenceEquals(FindWorkspaceAccount(provider, account.id), account))
                return;
            UpdateWorkspaceRefreshState(key.Provider, account, canceled: error is OperationCanceledException);
            if (phase != RefreshPhase.Idle)
                return;

            if (error is null)
            {
                _dirtyRefreshProviders.Add(provider);
                if (!_isShuttingDown)
                    NotifyStatsChanged();
            }
            else
                UpdateWorkspaceOverview();
        }

        return account switch
        {
            CloudAccount cloud => new(key, token => _googleRadar.UpdateAccountDataAsync(cloud, token, batchLogin),
                3, TimeSpan.FromSeconds(15), Update,
                IsolatedAntigravity: IsIsolatedAntigravity(cloud)),
            CodexAccount codex => new(key, token => UpdateCodexAccountData(codex, token, reuseServer),
                3, TimeSpan.FromSeconds(15), Update, (error, token) => RecoverCodexAsync(codex, error, token),
                error => error is not CodexCliAuthenticationException && !IsLegacyCodexAuthError(error)),
            ApiProjectAccount project => new(key, token => _apiProjects.RefreshAsync(project, token),
                2, TimeSpan.FromSeconds(30), Update, ShouldRetry: error => error is not UnauthorizedAccessException),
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
        _pendingRefreshSaves[provider] = provider switch
        {
            AiProvider.Antigravity => _accountManager.SaveAccountsAsync(),
            AiProvider.Codex => _codexAccountManager.SaveAccountsAsync(),
            AiProvider.OpenAiApi or AiProvider.GeminiApi => SaveApiProjectsAsync(),
            _ => Task.CompletedTask
        };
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
        Loaded -= OnInitialLoad;
        _loginCts?.Cancel();
        _backgroundRefreshCts?.Cancel();
        _backgroundRefreshCts?.Dispose();
        _backgroundRefreshCts = null;
        await _codexCli.SetReuseEnabledAsync(false);
        await _accountDigestCoordinator.StopAsync();

        await _refreshCoordinator.StopAsync();
        if (_loadAccountsTask is not null)
            await _loadAccountsTask;
        await Task.WhenAll(_pendingRefreshSaves.Values);
    }
}
