using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.PlatformImplementations;
using AIUsageMonitor.Localization;
using static AIUsageMonitor.Services.CodexApiService;

namespace AIUsageMonitor.Services;

internal sealed partial class CodexCliService
{
    internal sealed record Identity(string Email, string Plan);
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _profileLocks = new();
    private readonly ICliPlatform _platform;
    private string? _executablePath;

    public CodexCliService(ICliPlatform platform) => _platform = platform;

    internal CodexCliService(string executablePath) : this(CliPlatform.Current) => _executablePath = executablePath;

    // Stop a reusable server and keep new reads out until commit or rollback.
    internal Task ReauthenticateAsync(Guid home, Guid candidate, string email, Func<Task> save,
        CancellationToken token, Func<Task>? recoverMissing = null) =>
        WithProfileLockAsync(home, async () =>
        {
            token.ThrowIfCancellationRequested();
            if (await Task.Run(() => TerminalProtection.LoginMissing(home), token))
            {
                // Without the previous claims we cannot safely share that home's conversations.
                if (recoverMissing == null)
                    throw new CodexCliAuthenticationException("errors.codex_cli_select_card");
                if (await Task.Run(() => ExternalLogin.TryCodexProfile(candidate, email), token) == null)
                    throw new CodexCliAuthenticationException("errors.codex_cli_unverified");
                await recoverMissing();
            }
            else await TerminalProtection.ReauthenticateAsync(home, candidate, save, email);
            return true;
        }, token);

#if MAC_PERSONAL || WINDOWS_PROJECTS
    internal Task<TerminalModel[]> ListTerminalModelsAsync(Guid profile, string email, CancellationToken token) =>
        WithTerminalServerAsync(profile, email, async server =>
        {
            var models = await ReadModelsAsync(server);
            RequireEmail(await ReadIdentityAsync(server), email);
            return models;
        }, token);

    private static async Task<TerminalModel[]> ReadModelsAsync(Server server)
    {
        var models = new List<TerminalModel>();
        await foreach (var row in ReadPagesAsync(server, "model/list", new JsonObject { ["includeHidden"] = false }))
        {
            if (Property(row, "hidden").ValueKind is not (JsonValueKind.False or JsonValueKind.Undefined))
                continue;
            // Older catalogs omit modalities. A terminal prompt requires text input.
            var inputs = Property(row, "inputModalities");
            if (inputs.ValueKind != JsonValueKind.Undefined && (inputs.ValueKind != JsonValueKind.Array ||
                !inputs.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.ValueEquals("text"))))
                continue;
            var model = String(row, "model") ?? String(row, "id");
            if (!TerminalLaunchOptions.IsValidModel(model)) continue;
            var supported = Property(row, "supportedReasoningEfforts");
            string[] efforts = supported.ValueKind == JsonValueKind.Array
                ? TerminalLaunchOptions.CodexEfforts.Intersect(supported.EnumerateArray()
                    .Select(item => String(item, "reasoningEffort")).OfType<string>(), StringComparer.Ordinal).ToArray()
                : [];
            models.Add(new(model!, efforts));
        }
        return models.DistinctBy(model => model.Id, StringComparer.Ordinal).ToArray();
    }

    internal Task<TerminalConversation[]> ListTerminalConversationsAsync(
        Guid profile, string email, string folder, CancellationToken token) =>
        WithTerminalServerAsync(profile, email, async server =>
        {
            var result = await ReadConversationsAsync(server, ConversationFolder(folder));
            RequireEmail(await ReadIdentityAsync(server), email);
            return result;
        }, token);

    internal Task ArchiveTerminalConversationAsync(Guid profile, string email, string folder,
        TerminalConversation selected, CancellationToken token) =>
        WithTerminalServerAsync(profile, email, server => ArchiveConversationAsync(server, folder, selected, async () =>
        {
            RequireEmail(await ReadIdentityAsync(server), email);
            TerminalProtection.RequireIdle(profile);
        }), token);

#if WINDOWS_PROJECTS
    internal Task<TerminalModel[]> ListApiModelsAsync(string home, CancellationToken token) =>
        WithApiServerAsync(home, ReadModelsAsync, token);

    internal Task<TerminalConversation[]> ListApiConversationsAsync(string home, string folder, CancellationToken token) =>
        WithApiServerAsync(home, server => ReadConversationsAsync(server, ConversationFolder(folder)), token);

    internal Task ArchiveApiConversationAsync(string home, string folder, TerminalConversation selected,
        CancellationToken token) =>
        WithApiServerAsync(home, server => ArchiveConversationAsync(server, folder, selected, () =>
        {
            OpenAiTerminal.RequireIdle(home);
            return Task.CompletedTask;
        }), token);

    // The caller serializes access to this private API home. Probes never borrow
    // a signed-in account's server or read its credentials.
    private static Task<T> WithApiServerAsync<T>(string home, Func<Server, Task<T>> action, CancellationToken token) =>
        WithTerminalTimeoutAsync(async ct =>
        {
            OpenAiTerminal.RequireIdle(home);
            await using var server = new Server(OpenAiTerminal.StartProbe(home)) { Token = ct };
            await server.InitializeAsync();
            var result = await action(server);
            ct.ThrowIfCancellationRequested();
            return result;
        }, token);
#endif

    private static async Task<bool> ArchiveConversationAsync(Server server, string folder,
        TerminalConversation selected, Func<Task> verify)
    {
        var cwd = ConversationFolder(folder);
        // A picker selection can outlive its thread or account. Recheck membership
        // in the active list and the current metadata before moving it to archive.
        if (selected.Id == Guid.Empty || !(await ReadConversationsAsync(server, cwd)).Contains(selected))
            throw new CodexCliException("errors.terminal_changed");
        var id = selected.Id.ToString("D");
        var response = await server.RequestAsync("thread/read",
            new JsonObject { ["threadId"] = id, ["includeTurns"] = false });
        if (Conversation(Property(response, "thread"), cwd) != selected)
            throw new CodexCliException("errors.terminal_changed");
        await verify();
        server.Token.ThrowIfCancellationRequested();
        await server.RequestAsync("thread/archive", new JsonObject { ["threadId"] = id });
        return true;
    }

    private static string ConversationFolder(string folder)
    {
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder) || new DirectoryInfo(folder).LinkTarget != null)
            throw new CodexCliException("errors.terminal_folder");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    }

    private static async Task<TerminalConversation[]> ReadConversationsAsync(Server server, string cwd)
    {
        var filter = new JsonObject
        {
            ["cwd"] = cwd, ["sourceKinds"] = new JsonArray("cli"), ["archived"] = false,
            ["sortKey"] = "updated_at", ["useStateDbOnly"] = true
        };
        var results = new List<TerminalConversation>();
        await foreach (var row in ReadPagesAsync(server, "thread/list", filter))
            if (Conversation(row, cwd) is { } item) results.Add(item);
        return results.OrderByDescending(item => item.UpdatedAt).DistinctBy(item => item.Id).ToArray();
    }

    // Do not project the CLI's preview, title, turns or file location into the UI.
    private static TerminalConversation? Conversation(JsonElement row, string cwd)
    {
        if (String(row, "source") != "cli" ||
            Property(row, "parentThreadId").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ||
            Property(row, "ephemeral").ValueKind != JsonValueKind.False ||
            Property(row, "archived").ValueKind is not (JsonValueKind.False or JsonValueKind.Undefined) ||
            String(Property(row, "status"), "type") is not ("notLoaded" or "idle") ||
            !Guid.TryParseExact(String(row, "id"), "D", out var id) || id == Guid.Empty ||
            String(row, "cwd") is not { Length: > 0 } path ||
            Property(row, "updatedAt") is not { ValueKind: JsonValueKind.Number } updated ||
            !updated.TryGetInt64(out long seconds) || seconds is <= 0 or > 253402300799)
            return null;
        if (!Path.TrimEndingDirectorySeparator(path).Equals(cwd,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return null;
        return new(id, DateTimeOffset.FromUnixTimeSeconds(seconds));
    }

    private Task<T> WithTerminalServerAsync<T>(Guid profile, string email, Func<Server, Task<T>> action,
        CancellationToken token) =>
        WithTerminalTimeoutAsync(ct => WithProfileLockAsync(profile, () =>
        {
            var auth = new FileInfo(Path.Combine(LocalAppData.CheckedProfileDirectory(profile), "auth.json"));
            if (!auth.Exists || auth.LinkTarget != null || auth.Length == 0)
                throw new CodexCliAuthenticationException("errors.codex_cli_signed_out");
            TerminalProtection.RequireIdle(profile);
            return WithServerAsync(profile, async server =>
            {
                RequireEmail(await ReadIdentityAsync(server), email);
                return await action(server);
            }, ct);
        }, ct), token);

    private static async Task<T> WithTerminalTimeoutAsync<T>(Func<CancellationToken, Task<T>> action,
        CancellationToken token, int seconds = 6)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            timeout.Token.ThrowIfCancellationRequested();
            return await action(timeout.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException(LocalizationManager.Text("errors.codex_cli_timeout"));
        }
    }

    private static async IAsyncEnumerable<JsonElement> ReadPagesAsync(Server server, string method, JsonObject filter)
    {
        const int pageSize = 32;
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        for (int page = 0; page < 4; page++)
        {
            var parameters = filter.DeepClone().AsObject();
            parameters["limit"] = pageSize;
            if (cursor != null) parameters["cursor"] = cursor;
            var response = await server.RequestAsync(method, parameters);
            var data = Property(response, "data");
            if (data.ValueKind != JsonValueKind.Array) throw new CodexCliException("errors.codex_cli_command");
            foreach (var row in data.EnumerateArray().Take(pageSize)) yield return row;
            cursor = String(response, "nextCursor");
            if (cursor is not { Length: > 0 and <= 4096 } || !cursors.Add(cursor)) break;
        }
    }

    // Verify in a fresh app-server, then release it before handing the profile to the TTY.
    internal async Task<string> VerifyTerminalAsync(Guid profile, string email, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        return await WithProfileLockAsync(profile, async () =>
        {
            var home = GetProfileDirectory(profile);
            if (!File.Exists(Path.Combine(home, "auth.json")))
                throw new CodexCliAuthenticationException("errors.codex_cli_signed_out");
            var identity = await WithServerAsync(profile, server => ReadIdentityAsync(server), timeout.Token);
            RequireEmail(identity, email);
            return _executablePath!;
        }, timeout.Token);
    }
#endif

    // The CLI writes auth.json before we can verify the browser identity. Never
    // point login at a live profile. Only a durable account save adopts the new one.
    internal async Task LoginAndSaveAsync(string? expectedEmail, Func<Guid, Identity, Task> save, CancellationToken token)
    {
        var profile = Guid.NewGuid();
        try
        {
            var identity = await Task.Run(() => LoginAsync(profile, token), token);
            token.ThrowIfCancellationRequested();
            if (expectedEmail is not null) RequireEmail(identity, expectedEmail);
            await save(profile, identity);
        }
        catch (CodexLoginRecoveryException) { throw; }
        catch
        {
            await DiscardProfileAsync(profile);
            throw;
        }
    }

    internal async Task DiscardProfileAsync(Guid profile)
    {
        try { await DeleteLocalProfileAsync(profile); }
        catch (Exception ex) { Log.Error("Codex CLI profile cleanup failed", ex); }
    }

    internal async Task<Identity> LoginAsync(Guid profileId, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            return await WithProfileLockAsync(profileId, async () =>
            {
                CreateProfileDirectory(profileId);
                var auth = Path.Combine(GetProfileDirectory(profileId), "auth.json");
                var previous = File.GetLastWriteTimeUtc(auth);
                int exitCode = await RunCommandAsync(profileId, CodexCommand.Login, timeout.Token);
                if (exitCode == 0)
                    return await WithServerAsync(profileId, server => ReadIdentityAsync(server), timeout.Token);

                // A repeated browser callback can fail after the first one saved a valid session.
                // Never accept stale credentials left by an earlier login attempt.
                timeout.Token.ThrowIfCancellationRequested();
                if (!File.Exists(auth) || File.GetLastWriteTimeUtc(auth) == previous)
                    throw new CodexCliException("errors.codex_cli_login_failed");
                return await VerifySavedLoginAsync(profileId, timeout.Token);
            }, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(LocalizationManager.Text("errors.codex_cli_timeout"));
        }
    }

    private async Task<Identity> VerifySavedLoginAsync(Guid profileId, CancellationToken token)
    {
        using var check = CancellationTokenSource.CreateLinkedTokenSource(token);
        check.CancelAfter(TimeSpan.FromSeconds(12));
        return await WithServerAsync(profileId, async server =>
        {
            var identity = await ReadIdentityAsync(server);
            var result = await server.RequestAsync("account/rateLimits/read");
            if (Property(result, "rateLimits").ValueKind != JsonValueKind.Object)
                throw new CodexCliException("errors.codex_cli_login_failed");
            return identity;
        }, check.Token);
    }

    public async Task<CodexUsageResponse> ReadUsageAsync(Guid profileId, string expectedEmail, CancellationToken cancellationToken = default, bool reuseServer = false)
    {
        if (!Directory.Exists(GetProfileDirectory(profileId)))
            throw new CodexCliAuthenticationException("errors.codex_cli_signed_out");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            return await WithProfileLockAsync(profileId, () => WithServerAsync(profileId, async server =>
            {
                var identity = await ReadIdentityAsync(server);
                RequireEmail(identity, expectedEmail);

                JsonElement response;
                try
                {
                    response = await server.RequestAsync("account/rateLimits/read");
                }
                catch (CodexCliAuthenticationException)
                {
                    identity = await ReadIdentityAsync(server, refreshToken: true);
                    RequireEmail(identity, expectedEmail);
                    response = await server.RequestAsync("account/rateLimits/read");
                }
                var limits = Property(response, "rateLimits");
                var credits = Property(limits, "credits");
                var balance = Property(credits, "balance");
                var plan = String(limits, "planType");
                if (string.IsNullOrWhiteSpace(plan)) plan = identity.Plan;
                return new CodexUsageResponse
                {
                    PlanType = plan,
                    SubscriptionUntil = await ReadSubscriptionUntilAsync(profileId, identity.Email, plan, timeout.Token),
                    RateLimit = new RateLimitDetails
                    {
                        PrimaryWindow = ReadWindow(Property(limits, "primary")),
                        SecondaryWindow = ReadWindow(Property(limits, "secondary"))
                    },
                    Credits = credits.ValueKind == JsonValueKind.Object ? new CreditDetails
                    {
                        HasCredits = Property(credits, "hasCredits").ValueKind == JsonValueKind.True,
                        Unlimited = Property(credits, "unlimited").ValueKind == JsonValueKind.True,
                        Balance = balance.ValueKind is JsonValueKind.String or JsonValueKind.Number ? balance : null
                    } : null
                };
            }, timeout.Token, reuseServer), timeout.Token, reuseServer);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(LocalizationManager.Text("errors.codex_cli_timeout"));
        }
    }

    // Optional display hint from the CLI's own cached ID token. Never use these
    // unverified claims for authentication, entitlement or billing decisions.
    internal static async Task<DateTimeOffset?> ReadSubscriptionUntilAsync(
        Guid profileId, string? email, string? plan, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(plan) ||
            plan.Equals("free", StringComparison.OrdinalIgnoreCase)) return null;
        return (await ReadProfileMetadataAsync(profileId, email, plan, token).ConfigureAwait(false)).Until;
    }

    // A workspace hint can only restrict the active-terminal read. The server
    // still needs to confirm the current workspace before quotas are published.
    internal static async Task<(string? Workspace, DateTimeOffset? Until)> ReadProfileMetadataAsync(
        Guid profileId, string? email, string? plan, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(email)) return default;
        try
        {
            var file = new FileInfo(Path.Combine(LocalAppData.CheckedProfileDirectory(profileId), "auth.json"));
            if (!file.Exists || file.LinkTarget != null || file.Length > 256 * 1024) return default;
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var auth = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            if (ReadProfileHint(Property(auth.RootElement, "tokens"), email) is not { } hint) return default;
            bool paidMatch = !string.IsNullOrWhiteSpace(plan) && !plan.Equals("free", StringComparison.OrdinalIgnoreCase)
                && ProviderPlans.SameCodexPlan(plan, hint.Plan);
            return (hint.Id, paidMatch ? hint.Until : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or ArgumentException)
        {
            // Missing or partially rewritten credentials must not break usage refresh.
            return default;
        }
    }

    private static (string Id, string? Plan, DateTimeOffset? Until)? ReadProfileHint(JsonElement tokens, string email)
    {
        var id = String(tokens, "account_id");
        var parts = String(tokens, "id_token")?.Split('.', 3);
        if (string.IsNullOrWhiteSpace(id) || parts is not { Length: 3 } ||
            parts[0].Length == 0 || parts[2].Length == 0 || parts[2].Contains('.')) return null;

        using var payload = JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(parts[1]));
        var claims = Property(payload.RootElement, "https://api.openai.com/auth");
        if (!email.Equals(String(payload.RootElement, "email"), StringComparison.OrdinalIgnoreCase) ||
            id != String(claims, "chatgpt_account_id")) return null;
        var value = Property(claims, "chatgpt_subscription_active_until");
        return (id, String(claims, "chatgpt_plan_type"),
            value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var end) &&
            end > DateTimeOffset.UtcNow ? end : null);
    }

#if WINDOWS_PROJECTS
    // The running terminal alone owns token renewal. Never start an app-server,
    // copy auth.json, or persist the short-lived bearer on the account.
    internal static async Task<CodexUsageResponse> ReadActiveUsageAsync(CodexApiService api,
        Guid profile, string email, string workspace, CancellationToken token)
    {
        static bool Valid(WindowSnapshot? window) => window is null or
            { HasUsedPercent: true, UsedPercent: >= 0 and <= 100, LimitWindowSeconds: > 0,
              ResetAt: > 0 and <= 253402300799 };

        try
        {
            var login = await ReadAsync();
            var usage = await api.FetchUsageAsync(login.Access, login.Id, token);
            if (usage?.AccountId != login.Id ||
                usage.Email != null && !email.Equals(usage.Email, StringComparison.OrdinalIgnoreCase) ||
                usage.RateLimit is not { } limits ||
                limits.PrimaryWindow == null && limits.SecondaryWindow == null ||
                !Valid(limits.PrimaryWindow) || !Valid(limits.SecondaryWindow) ||
                await ReadAsync() != login)
                throw new TerminalBusyException();

            // The API confirms the workspace, but must not change login ownership.
            usage.AccountId = string.Empty;
            usage.Email = null;
            if (ProviderPlans.SameCodexPlan(usage.PlanType, login.Plan))
                usage.SubscriptionUntil = login.Until;
            return usage;
        }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or ArgumentException ||
             ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden }))
        {
            // A partial write or expired token is temporary. The terminal watcher
            // requests a normal CLI read after exit, leaving the last good values intact.
            throw new TerminalBusyException();
        }

        async Task<(string Id, string Access, string? Plan, DateTimeOffset? Until)> ReadAsync()
        {
            token.ThrowIfCancellationRequested();
            var home = LocalAppData.CheckedProfileDirectory(profile);
            var file = new FileInfo(Path.Combine(home, "auth.json"));
            if (string.IsNullOrWhiteSpace(email) || !file.Exists || file.LinkTarget != null ||
                file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length is <= 0 or > 256 * 1024)
                throw new TerminalBusyException();
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var auth = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            var tokens = Property(auth.RootElement, "tokens");
            var access = String(tokens, "access_token");
            if (String(auth.RootElement, "auth_mode") is not (null or "chatgpt") ||
                !string.IsNullOrEmpty(String(auth.RootElement, "OPENAI_API_KEY")) ||
                ReadProfileHint(tokens, email) is not { } hint ||
                !string.IsNullOrEmpty(workspace) && workspace != hint.Id ||
                hint.Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) ||
                string.IsNullOrWhiteSpace(access) || access.Any(c => c is < '!' or > '~'))
                throw new TerminalBusyException();
            return (hint.Id, access, hint.Plan, hint.Until);
        }
    }
#endif

    internal Task DeleteLocalProfileAsync(Guid profileId) =>
        WithProfileLockAsync(profileId, async () =>
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    await Task.Run(() => LocalAppData.DeleteProfile(profileId));
                    break;
                }
                catch (IOException ex) when (attempt < 5 && _platform.IsProfileBusy(ex))
                {
                    await Task.Delay(50 << attempt);
                }
            }
            return true;
        }, CancellationToken.None);

    public async Task LogoutAsync(Guid profileId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await WithProfileLockAsync(profileId, async () =>
            {
                if (Directory.Exists(GetProfileDirectory(profileId)) &&
                    await RunCommandAsync(profileId, CodexCommand.Logout, timeout.Token) != 0)
                    throw new CodexCliException("errors.codex_cli_command");
                return true;
            }, timeout.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException(LocalizationManager.Text("errors.codex_cli_timeout"));
        }
    }

    private void CreateProfileDirectory(Guid profileId) =>
        _platform.CreateProfileDirectory(CliTool.Codex, GetProfileDirectory(profileId));

    private static string GetProfileDirectory(Guid profileId)
    {
        if (OperatingSystem.IsWindows()) return LocalAppData.ProfileDirectory(profileId);
        var directory = LocalAppData.CheckedProfileDirectory(profileId);
        if (new FileInfo(Path.Combine(directory, "auth.json")).LinkTarget != null)
            throw new IOException("Unexpected Codex credentials link.");
        return directory;
    }

    private async Task<T> WithProfileLockAsync<T>(Guid profileId, Func<Task<T>> action, CancellationToken token, bool reuseServer = false)
    {
        var gate = _profileLocks.GetOrAdd(profileId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try
        {
            if (!reuseServer && TakeIdle(profileId) is { } idle)
                await idle.Server.DisposeAsync();
            return await action();
        }
        finally
        {
            gate.Release();
        }
    }

    private static void RequireEmail(Identity identity, string expectedEmail)
    {
        if (!string.Equals(identity.Email, expectedEmail, StringComparison.OrdinalIgnoreCase))
            throw new CodexCliAuthenticationException("errors.codex_cli_wrong_account");
    }

    private static async Task<Identity> ReadIdentityAsync(Server server, bool refreshToken = false)
    {
        var response = await server.RequestAsync("account/read", new JsonObject { ["refreshToken"] = refreshToken });
        var account = Property(response, "account");
        var email = String(account, "email");
        if (String(account, "type") != "chatgpt" || string.IsNullOrWhiteSpace(email))
            throw new CodexCliAuthenticationException("errors.codex_cli_signed_out");

        return new Identity(email, String(account, "planType") ?? "");
    }

    private static WindowSnapshot? ReadWindow(JsonElement window)
    {
        var used = Property(window, "usedPercent");
        if (used.ValueKind != JsonValueKind.Number || !used.TryGetDouble(out var percent))
            return null;

        var minutes = Property(window, "windowDurationMins");
        var reset = Property(window, "resetsAt");
        return new WindowSnapshot
        {
            UsedPercent = (int)Math.Round(Math.Clamp(percent, 0, 100)),
            LimitWindowSeconds = minutes.ValueKind == JsonValueKind.Number &&
                minutes.TryGetInt32(out var duration) && duration is > 0 and <= int.MaxValue / 60
                ? duration * 60 : 0,
            ResetAt = reset.ValueKind == JsonValueKind.Number && reset.TryGetInt64(out var timestamp) &&
                timestamp is > 0 and <= 253402300799 ? timestamp : 0
        };
    }

    private static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property)
            ? property : default;

    private static string? String(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.String } property ? property.GetString() : null;

    // Keep at most one idle server for repeat clicks. The profile gate owns
    // the process throughout a request, including eviction and shutdown.
    private sealed record Idle(Guid Profile, Server Server, DateTime AuthModified);
    private readonly object _idleLock = new();
    private Idle? _idle;
    private bool _reuseEnabled = true;
    private static readonly TimeSpan IdleLifetime = TimeSpan.FromSeconds(10);

    private Idle? TakeIdle(Guid profile, Idle? expected = null)
    {
        lock (_idleLock)
        {
            if (_idle is not { } idle || idle.Profile != profile ||
                (expected != null && !ReferenceEquals(expected, idle)))
                return null;
            _idle = null;
            return idle;
        }
    }

    internal Task SetReuseEnabledAsync(bool enabled)
    {
        Idle? idle;
        lock (_idleLock)
        {
            _reuseEnabled = enabled;
            idle = _idle;
        }
        return !enabled && idle != null ? EvictAsync(idle) : Task.CompletedTask;
    }

    private async Task EvictAsync(Idle idle)
    {
        try
        {
            await WithProfileLockAsync(idle.Profile, async () =>
            {
                if (TakeIdle(idle.Profile, idle) != null)
                    await idle.Server.DisposeAsync();
                return true;
            }, CancellationToken.None, reuseServer: true);
        }
        catch (Exception ex) { Log.Error("Could not stop idle Codex server", ex); }
    }

    private async Task ExpireAsync(Idle idle)
    {
        await Task.Delay(IdleLifetime);
        await EvictAsync(idle);
    }

    private async Task<T> WithServerAsync<T>(Guid profileId, Func<Server, Task<T>> action,
        CancellationToken token, bool reuseServer = false)
    {
        var auth = Path.Combine(GetProfileDirectory(profileId), "auth.json");
        var cached = reuseServer ? TakeIdle(profileId) : null;
        Server? server = cached?.Server;
        try
        {
            if (cached != null && (cached.Server.HasExited || !File.Exists(auth) ||
                File.GetLastWriteTimeUtc(auth) != cached.AuthModified))
            {
                server = null;
                await cached.Server.DisposeAsync();
            }

            if (server == null)
            {
                server = new Server(Start(profileId, CodexCommand.AppServer)) { Token = token };
                await server.InitializeAsync();
            }
            else
                server.Token = token;

            var result = await action(server);
            token.ThrowIfCancellationRequested();
            if (reuseServer && File.Exists(auth) && !server.HasExited)
            {
                var modified = File.GetLastWriteTimeUtc(auth);
                lock (_idleLock)
                {
                    if (_reuseEnabled && _idle == null)
                    {
                        server.Token = default;
                        _idle = new Idle(profileId, server, modified);
                        server = null;
                        _ = ExpireAsync(_idle);
                    }
                }
            }
            return result;
        }
        finally
        {
            if (server != null) await server.DisposeAsync();
        }
    }

    private async Task<int> RunCommandAsync(Guid profileId, CodexCommand command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = Start(profileId, command);
        try
        {
            _ = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            return process.ExitCode;
        }
        finally
        {
            await StopAsync(process);
        }
    }

    private Process Start(Guid profileId, CodexCommand command, bool privateServer = false)
    {
        if (!File.Exists(_executablePath))
            _executablePath = _platform.FindExecutable(CliTool.Codex) ?? throw new CodexCliException(_platform.CodexMissingKey);
        var start = CliProcess.Codex(_platform, _executablePath, GetProfileDirectory(profileId), command);
        if (privateServer)
        {
            start.ArgumentList.Insert(0, "--no-daemon");
            // This process starts inside the managed home. A configured
            // sqlite_home otherwise takes precedence over CODEX_SQLITE_HOME.
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("sqlite_home='.'");
            CliProcess.IsolateContext(start);
        }
        var process = Process.Start(start) ?? throw new CodexCliException("errors.codex_cli_command");
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        return process;
    }

    private static async Task StopAsync(Process process)
    {
        if (process.HasExited)
            return;

        try
        {
            process.Kill();
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
            return;
        }

        await process.WaitForExitAsync();
    }

    private sealed partial class Server(Process process) : IAsyncDisposable
    {
        internal CancellationToken Token { get; set; }
        internal bool HasExited => process.HasExited;

        public async ValueTask DisposeAsync()
        {
            try { await StopAsync(process); }
            finally { process.Dispose(); }
        }

        private int _requestId;

        internal async Task InitializeAsync(bool experimental = false)
        {
            var parameters = new JsonObject
            {
                ["clientInfo"] = new JsonObject
                {
                    ["name"] = "ai_usage_monitor", ["title"] = AppBrand.Name, ["version"] = AppRelease.Version
                }
            };
            if (experimental) parameters["capabilities"] = new JsonObject { ["experimentalApi"] = true };
            await RequestAsync("initialize", parameters);
            await SendAsync("""{"method":"initialized"}""");
        }

        public async Task SendAsync(string line)
        {
            await process.StandardInput.WriteLineAsync(line.AsMemory(), Token);
            await process.StandardInput.FlushAsync(Token);
        }

        public async Task<JsonElement> RequestAsync(string method, JsonObject? parameters = null)
        {
            var id = ++_requestId;
            var request = new JsonObject
            {
                ["id"] = id, ["method"] = method, ["params"] = parameters ?? new JsonObject()
            };
            await SendAsync(request.ToJsonString());
            return await ReadResultAsync(id);
        }

        private async Task<JsonElement> ReadResultAsync(int id)
        {
            while (await process.StandardOutput.ReadLineAsync(Token) is { } line)
            {
                using var document = JsonDocument.Parse(line);
                var message = document.RootElement;
                var responseId = Property(message, "id");
                if (responseId.ValueKind != JsonValueKind.Number || !responseId.TryGetInt32(out var value) || value != id)
                    continue;

                var error = String(Property(message, "error"), "message");
                if (error is not null &&
                    (error.Contains("401", StringComparison.Ordinal) ||
                     error.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) ||
                     error.Contains("sign in", StringComparison.OrdinalIgnoreCase) ||
                     error.Contains("not logged in", StringComparison.OrdinalIgnoreCase)))
                    throw new CodexCliAuthenticationException("errors.codex_cli_signed_out");

                var result = Property(message, "result");
                if (result.ValueKind == JsonValueKind.Object &&
                    Property(message, "error").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null &&
                    Property(message, "method").ValueKind == JsonValueKind.Undefined)
                    return result.Clone();
                break;
            }

            throw new CodexCliException("errors.codex_cli_command");
        }
    }
}
