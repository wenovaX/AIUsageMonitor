using AIUsageMonitor.Models;
using Request = AIUsageMonitor.Services.AccountOperations.Request;

namespace AIUsageMonitor.Services;

// Stateless provider commands. Each invocation requires a live window reservation.
internal sealed partial class AccountActions(AccountManagerService google, CodexAccountManagerService codex,
    CodexCliService cli, TokenStorageService tokens, GoogleRadarService radar,
    AccountFileService files, ApiProjectUsageService projects)
{
    internal Task<AccountResult?> ConnectCodexAsync(Request request, CodexAccount? existing, bool anonymous) =>
        request.RunAsync(async () =>
        {
            if (codex.IsReadOnly) return new(ErrorKey: "account.recovery");
            request.Check(AiProvider.Codex, existing);
            var targetProfile = existing?.CliProfileId;
#if MAC_PERSONAL || WINDOWS_PROJECTS
            await TerminalProtection.RequireIdleAsync(targetProfile);
            request.Check(AiProvider.Codex, existing);
#endif
            CodexAccount? connected = null;
            bool migrated = false;
            Guid? discard = null;

            async Task SaveAsync(Guid profile, CodexCliService.Identity identity)
            {
                request.Check(AiProvider.Codex, existing);
                var matches = codex.Accounts.Where(row =>
                    string.Equals(row.email, identity.Email, StringComparison.OrdinalIgnoreCase)).ToArray();
                var match = existing;
                if (match == null)
                {
                    // An email can belong to multiple workspaces. Never choose one by list order.
                    if (matches.Length > 1)
                    {
                        var profiles = matches.Select(row => row.CliProfileId).ToArray();
                        int index = await Task.Run(() => MatchLogin(profiles, profile, identity.Email), request.Token);
                        match = matches[index];
                        if (match.CliProfileId != profiles[index])
                            throw new CodexCliAuthenticationException("errors.codex_cli_wrong_account");
                    }
                    else match = matches.SingleOrDefault();
                }
                else if (!matches.Contains(match) || (matches.Length > 1 && targetProfile == null))
                    throw new CodexCliAuthenticationException("errors.codex_cli_wrong_account");

                var previous = existing != null ? targetProfile : match?.CliProfileId;
                var account = match ?? new CodexAccount
                {
                    name = identity.Email.Split('@')[0], email = identity.Email, IsAnonymous = anonymous
                };
                void CheckIdentity()
                {
                    request.Check(AiProvider.Codex, match);
                    if (account.CliProfileId != previous ||
                        !string.Equals(account.email, identity.Email, StringComparison.OrdinalIgnoreCase))
                        throw new CodexCliAuthenticationException("errors.codex_cli_wrong_account");
                    if (previous.HasValue && codex.Accounts.Any(a => a != account && a.CliProfileId == previous))
                        throw new CodexCliAuthenticationException("errors.codex_cli_duplicate");
                }

                async Task CommitAsync()
                {
                    CheckIdentity();
                    if (previous is Guid retained)
                    {
                        // A backup includes the card, not its login. Keep a home
                        // whose previous owner cannot be verified completely separate.
                        Task RecoverMissingAsync()
                        {
                            CheckIdentity();
                            if (matches.Length != 1)
                                throw new CodexCliAuthenticationException("errors.codex_cli_unverified");
                            return codex.SaveCliLoginAsync(account, profile, identity.Plan, request.Token, () =>
                            {
                                CheckIdentity();
                                TerminalProtection.RequireMissingLogin(retained);
                            });
                        }

                        await cli.ReauthenticateAsync(retained, profile, identity.Email, () =>
                        {
                            CheckIdentity();
                            return codex.SaveCliLoginAsync(account, retained, identity.Plan, request.Token);
                        }, request.Token, existing == null ? null : RecoverMissingAsync);
                        if (account.CliProfileId == retained) discard = profile;
                    }
                    else await codex.SaveCliLoginAsync(account, profile, identity.Plan, request.Token);
                    connected = account;
                    migrated = match != null && previous == null;
                }

                if (existing == null && match != null)
                    await request.ExclusiveAsync(new(AiProvider.Codex, match.id), match, CommitAsync);
                else
                    await CommitAsync();
            }

            Task LoginAsync() => cli.LoginAndSaveAsync(existing?.email, SaveAsync, request.Token);
            try
            {
                if (existing == null) await LoginAsync();
                else await request.ExclusiveAsync(new(AiProvider.Codex, existing.id), existing, LoginAsync);
            }
            catch (CodexCliException ex) { return new(ErrorKey: ex.MessageKey); }
            catch (TimeoutException) { return new(ErrorKey: "errors.codex_cli_timeout"); }
            // Cleanup must never throw inside LoginAndSaveAsync's rollback boundary.
            if (discard is Guid staged) await cli.DiscardProfileAsync(staged);
            if (migrated && connected != null && !google.LoadFailed && !google.Accounts.Any(a => a.id == connected.id) &&
                !codex.Accounts.Any(a => a != connected && (a.id == connected.id || a.account_id == connected.id)))
                await tokens.RemoveTokensAsync(connected.id);
            return new(connected);
        }, "errors.codex_cli_login_failed");

    private static int MatchLogin(Guid?[] profiles, Guid candidate, string email)
    {
        var login = ExternalLogin.TryCodexProfile(candidate, email)
            ?? throw new CodexCliAuthenticationException("errors.codex_cli_unverified");
        int match = -1;
        for (int i = 0; i < profiles.Length; i++)
        {
            // An unreadable sibling may be another copy of the same login.
            // Only the user can select the intended card in that case.
            if (profiles[i] is not Guid id || ExternalLogin.TryCodexProfile(id, email) is not { } candidateLogin)
                throw new CodexCliAuthenticationException("errors.codex_cli_unverified");
            if (candidateLogin != login) continue;
            if (match >= 0) throw new CodexCliAuthenticationException("errors.codex_cli_duplicate");
            match = i;
        }
        return match >= 0 ? match : throw new CodexCliAuthenticationException("errors.codex_cli_wrong_account");
    }

    internal string Export(AiProvider provider) => files.Export(provider);

    internal Task<AccountResult?> ImportAsync(Request request, AiProvider provider, string path) =>
        request.RunAsync(async () =>
        {
            if (provider == AiProvider.Codex ? codex.IsReadOnly : google.IsReadOnly)
                return new(ErrorKey: "account.recovery");
            await request.ExclusiveAsync(new(provider, null), null, () => files.ImportAsync(provider, path));
            return new();
        }, "errors.import_failed_detail");

    private AccountCleanup Cleanup(Func<AiProvider, string, Task> removeAlias) =>
        new(tokens, removeAlias, cli.DeleteLocalProfileAsync,
#if MACCATALYST || WINDOWS_PROJECTS
            AntigravityProfiles.Current.Remove);
#else
            _ => { });
#endif

    internal Task RetryCleanupAsync(Func<AiProvider, string, Task> removeAlias) => Cleanup(removeAlias).RetryAsync();

    internal Task<AccountResult?> RemoveAsync(Request request, AiProvider provider, IRefreshableAccount account,
        Func<AiProvider, string, Task> removeAlias) =>
        request.RunAsync(async () =>
        {
            if (account is CodexAccount && codex.IsReadOnly || account is CloudAccount && google.IsReadOnly)
                return new(ErrorKey: "account.recovery");
            var id = account.id;
            bool committed = false;
            try
            {
                await request.ExclusiveAsync(new(provider, id), account, async () =>
                {
#if WINDOWS_PROJECTS
                    if (account is ApiProjectAccount api && api.TerminalOwner is { } owner)
                    {
                        await Cleanup(removeAlias).RemoveAsync(new(owner.Provider, id), async () =>
                        {
                            request.Check(owner.Provider, api);
                            await projects.CommitAsync(api, null);
                            committed = true;
                        });
                        return;
                    }
#endif
                    if (account is ObservedAccount || account is ApiProjectAccount)
                    {
                        if (account is ObservedAccount observed) await request.RemoveObservedAsync(observed);
                        else await projects.CommitAsync((ApiProjectAccount)account, null);
                        committed = true;
                        await removeAlias(provider, id);
                        return;
                    }
                    var target = account is CodexAccount row
                        ? new AccountCleanup.Target(provider, id, row.CliProfileId, row.account_id)
                        : new AccountCleanup.Target(provider, id);
                    await Cleanup(removeAlias).RemoveAsync(target, async () =>
                    {
                        if (account is CodexAccount) await codex.RemoveAccountEntryAsync(id);
                        else await google.RemoveAccountEntryAsync(id);
                        committed = true;
                    });
                });
                return new();
            }
            catch (Exception ex) when (committed)
            {
                Log.Error($"Account cleanup failed ({ex.GetType().Name})");
                return new(ErrorKey: "settings.cleanup_failed");
            }
        }, account is ApiProjectAccount ? "api_projects.save_error" : "account.remove.save_failed");

    internal Task<AccountResult?> ConnectProjectAsync(Request request, AiProvider provider, string projectId,
        string credential, bool openAiKey = false) => request.RunAsync(async () =>
    {
        bool openAi = provider == AiProvider.OpenAiApi;
        bool valid = provider switch
        {
            AiProvider.OpenAiApi when openAiKey => projectId == "" && ApiProjectAccount.IsRegularOpenAiKey(credential),
            AiProvider.OpenAiApi => ApiProjectUsageService.IsValidOpenAiProjectId(projectId) &&
                ApiProjectAccount.IsAdminKey(credential),
            AiProvider.GeminiApi => !openAiKey && projectId == "" && ApiProjectAccount.IsGeminiKey(credential),
            _ => false
        };
        if (!valid) return new(ErrorKey: "api_projects.key_mismatch");

        string? geminiFingerprint = openAi ? null : ApiProjectUsageService.FingerprintGeminiKey(credential);
        string? openAiFingerprint = openAiKey ? ApiProjectUsageService.FingerprintOpenAiKey(credential) : null;
        string encrypted = await ApiProjectUsageService.ProtectCredentialAsync(credential);
        var existing = projects.Accounts.FirstOrDefault(a => a.Provider == provider &&
            a.ProjectId == projectId && a.GeminiKeyFingerprint == geminiFingerprint &&
            a.OpenAiKeyFingerprint == openAiFingerprint);
        var account = existing ?? new ApiProjectAccount
        {
            Provider = provider, ProjectId = projectId, GeminiKeyFingerprint = geminiFingerprint,
            OpenAiKeyFingerprint = openAiFingerprint
        };
        await request.ExclusiveAsync(new(provider, account.id), existing, async () =>
        {
            // Replacing an Admin key changes an existing project. Prove access
            // before committing so a typo cannot strand a working connection.
            if (existing != null && openAi && !openAiKey)
                await ApiProjectUsageService.VerifyAdminAsync(projectId, credential, request.Token);
            request.Token.ThrowIfCancellationRequested();
            await projects.CommitAsync(account, encrypted);
        });
        return new(account);
    }, "api_projects.connect_error");

#if !MACCATALYST
    internal Task<AccountResult?> ConnectGoogleAsync(Request request, CloudAccount? expected, bool anonymous) =>
        request.RunAsync(async () =>
        {
            if (google.IsReadOnly) return new(ErrorKey: "account.recovery");
            request.Check(AiProvider.Antigravity, expected);
            var login = await radar.AuthorizeAsync(request.Token);
            var info = await radar.GetUserInfoAsync(login.access_token, request.Token);
            request.Check(AiProvider.Antigravity, expected);
            var existing = google.Accounts.FirstOrDefault(a =>
                string.Equals(a.email, info.email, StringComparison.OrdinalIgnoreCase));
            if (expected != null && existing != expected) return new(ErrorKey: "errors.agy_mismatch");
            var account = new CloudAccount
            {
                email = info.email, name = info.name, avatar_url = info.picture,
                refresh_token = login.refresh_token ?? existing?.refresh_token ?? "",
                access_token = login.access_token, provider = "google", IsAnonymous = anonymous
            };
            await request.ExclusiveAsync(new(AiProvider.Antigravity, existing?.id ?? account.id), existing,
                () => google.SaveLoginAsync(account));
            return new(existing ?? account);
        }, "login.connection_failed");
#endif
}
