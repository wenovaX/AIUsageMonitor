using System.Diagnostics;
using AIUsageMonitor.Models;
using AIUsageMonitor.PlatformImplementations;

namespace AIUsageMonitor.Services;

internal sealed class RefreshProviders(AccountManagerService googleAccounts,
    CodexAccountManagerService codexAccounts, ApiProjectUsageService projects,
    GoogleRadarService google, CodexUsageService codex, CodexCliService cli) : IRefreshProviders
{
    public async Task<bool> LoadAsync()
    {
        var files = AccountFileData.ReadStartupAsync();
        var loads = new List<Task> { codexAccounts.LoadAccountsAsync(files) };
        if (ProviderAvailability.Antigravity) loads.Add(googleAccounts.LoadAccountsAsync(files));
        bool projectsLoaded = false;
        if (ProviderAvailability.OpenAiApi || ProviderAvailability.GeminiApi)
            loads.Add(LoadProjectsAsync());
        await Task.WhenAll(loads);
#if MAC_PERSONAL || WINDOWS_PROJECTS
        // Finish before allowing account changes. A broken history cannot block quota refresh.
        try { await ProjectMigration.RunAsync(codexAccounts.Accounts.Where(a => !a.HasCredentialConflict),
            googleAccounts.Accounts.Where(a => !a.HasCredentialConflict)); }
        catch (Exception ex) { Log.Error($"Project history migration deferred ({ex.GetType().Name})"); }
#endif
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
        // A private CLI can refresh in memory while a damaged peer prevents
        // persistence. Never turn these updates into retries against the file.
        AiProvider.Antigravity when googleAccounts.IsReadOnly => Task.CompletedTask,
        AiProvider.Codex when codexAccounts.IsReadOnly => Task.CompletedTask,
        AiProvider.Antigravity => googleAccounts.SaveAccountsAsync(),
        AiProvider.Codex => codexAccounts.SaveAccountsAsync(),
        AiProvider.OpenAiApi or AiProvider.GeminiApi => projects.SaveAsync(),
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    public Task StopReuseAsync() => cli.SetReuseEnabledAsync(false);

    // A missing profile does not change the platform's authentication policy.
    public Func<Task<string?>>? SharedLoginProbe => CliPlatform.Current.AllowsSharedAgyLogin
        ? AntigravityCliStatus.ReadLoginStatusAsync : null;

    public RefreshRequest Create(RefreshKey key, IRefreshableAccount account, Action<RefreshPhase, Exception?> update,
        SharedLoginBatch? batchLogin, bool reuseServer)
    {
#if WINDOWS
        update = WithDiagnostics(key, update);
#endif
        int attempt = 0;
        return account switch
        {
            CloudAccount cloud => new(key, token => google.UpdateAccountDataAsync(cloud, token,
                    batchLogin?.Current, ++attempt),
                3, TimeSpan.FromSeconds(15), update,
                ShouldRetry: ShouldRetrySubscription,
                IsolatedAntigravity: !CliPlatform.Current.AllowsSharedAgyLogin),
            CodexAccount row => new(key, token => codex.RefreshAsync(row, token, reuseServer),
                3, TimeSpan.FromSeconds(15), update, (error, token) => codex.RecoverAsync(row, error, token),
                ShouldRetrySubscription),
            ApiProjectAccount project => new(key, token => projects.RefreshAsync(project, token),
                2, TimeSpan.FromSeconds(30), update),
            _ => throw new ArgumentException("Unknown account provider.", nameof(account))
        };
    }

    private static bool ShouldRetrySubscription(Exception error)
    {
#if MAC_PERSONAL || WINDOWS_PROJECTS
        if (error is TerminalBusyException) return false;
#endif
        return error is not (CodexCliAuthenticationException or GoogleSignInRequiredException);
    }

#if WINDOWS
    private static Action<RefreshPhase, Exception?> WithDiagnostics(RefreshKey key, Action<RefreshPhase, Exception?> update)
    {
        long started = 0;
        return (phase, error) =>
        {
            if (phase == RefreshPhase.Running) started = Stopwatch.GetTimestamp();
            else if (started != 0)
            {
                double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                started = 0;
                SessionEvent? outcome = error switch
                {
                    OperationCanceledException => null,
                    null when phase != RefreshPhase.Idle => SessionEvent.RefreshDeferred,
                    null when elapsed >= 5000 => SessionEvent.RefreshSlow,
                    null => null,
                    CodexCliAuthenticationException or GoogleSignInRequiredException or UnauthorizedAccessException
                        => SessionEvent.RefreshAuthFailed,
                    HttpRequestException http when key.Provider == AiProvider.Codex && CodexUsageService.IsLegacyAuthError(http)
                        => SessionEvent.RefreshAuthFailed,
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
