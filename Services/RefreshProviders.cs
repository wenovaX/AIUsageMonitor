using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

internal sealed class RefreshProviders(AccountManagerService googleAccounts,
    CodexAccountManagerService codexAccounts, ApiProjectUsageService projects,
    GoogleRadarService google, CodexUsageService codex, CodexCliService cli) : IRefreshProviders
{
    public async Task<bool> LoadAsync()
    {
        var loads = new List<Task> { codexAccounts.LoadAccountsAsync() };
        if (ProviderAvailability.Antigravity) loads.Add(googleAccounts.LoadAccountsAsync());
        bool projectsLoaded = false;
        if (ProviderAvailability.OpenAiApi || ProviderAvailability.GeminiApi)
            loads.Add(LoadProjectsAsync());
        await Task.WhenAll(loads);
        return projectsLoaded;

        async Task LoadProjectsAsync()
        {
            try
            {
                await projects.LoadAsync();
                projectsLoaded = true;
            }
            catch (Exception ex) { Log.Error("Unable to load API projects", ex); }
        }
    }

    public Task SaveAsync(AiProvider provider) => provider switch
    {
        AiProvider.Antigravity => googleAccounts.SaveAccountsAsync(),
        AiProvider.Codex => codexAccounts.SaveAccountsAsync(),
        AiProvider.OpenAiApi or AiProvider.GeminiApi => projects.SaveAsync(),
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    public Task StopReuseAsync() => cli.SetReuseEnabledAsync(false);

    private static bool IsIsolated(string id)
    {
#if MACCATALYST
        return AntigravityProfiles.Current.IsLinked(id);
#else
        return false;
#endif
    }

    // Only shared CLI homes need a batch-wide status check.
    public Lazy<Task<string?>>? BatchLogin((AiProvider Provider, IRefreshableAccount Account)[] accounts) =>
        accounts.Any(item => item.Provider == AiProvider.Antigravity && !IsIsolated(item.Account.id))
            ? new(AntigravityCliStatus.ReadLoginStatusAsync) : null;

    public RefreshRequest Create(RefreshKey key, IRefreshableAccount account, Action<RefreshPhase, Exception?> update,
        Lazy<Task<string?>>? batchLogin, bool reuseServer)
    {
#if WINDOWS
        update = WithDiagnostics(key, update);
#endif
        return account switch
        {
            CloudAccount cloud => new(key, token => google.UpdateAccountDataAsync(cloud, token, batchLogin?.Value),
                3, TimeSpan.FromSeconds(15), update, IsolatedAntigravity: IsIsolated(cloud.id)),
            CodexAccount row => new(key, token => codex.RefreshAsync(row, token, reuseServer),
                3, TimeSpan.FromSeconds(15), update, (error, token) => codex.RecoverAsync(row, error, token),
                error => error is not CodexCliAuthenticationException),
            ApiProjectAccount project => new(key, token => projects.RefreshAsync(project, token),
                2, TimeSpan.FromSeconds(30), update),
            _ => throw new ArgumentException("Unknown account provider.", nameof(account))
        };
    }

#if WINDOWS
    private static Action<RefreshPhase, Exception?> WithDiagnostics(RefreshKey key, Action<RefreshPhase, Exception?> update)
    {
        long started = 0;
        return (phase, error) =>
        {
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
                    HttpRequestException http when CodexUsageService.IsLegacyAuthError(http) => SessionEvent.RefreshAuthFailed,
                    HttpRequestException { StatusCode: null } => SessionEvent.RefreshTransportFailed,
                    TimeoutException => SessionEvent.RefreshTimeout,
                    _ => SessionEvent.RefreshFailed
                };
                if (outcome.HasValue) SessionLog.Record(outcome.Value, provider: key.Provider, elapsedMs: elapsed);
            }
            update(phase, error);
        };
    }
#endif
}
