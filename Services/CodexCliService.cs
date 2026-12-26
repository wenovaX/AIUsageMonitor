using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIUsageMonitor.Localization;
using static AIUsageMonitor.Services.CodexApiService;

namespace AIUsageMonitor.Services;

internal sealed class CodexCliService
{
    internal sealed record Identity(string Email, string Plan);
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _profileLocks = new();
    private string? _executablePath;

    public CodexCliService() { }

    internal CodexCliService(string executablePath) => _executablePath = executablePath;

    // The CLI writes auth.json before we can verify the browser identity. Never
    // point login at a live profile. Only a durable account save adopts the new one.
    internal async Task LoginAndSaveAsync(string? expectedEmail, Func<Guid, Identity, Task> save, CancellationToken token)
    {
        var profile = Guid.NewGuid();
        try
        {
            var identity = await LoginAsync(profile, token);
            token.ThrowIfCancellationRequested();
            if (expectedEmail is not null) RequireEmail(identity, expectedEmail);
            await save(profile, identity);
        }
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
                int exitCode = await RunCommandAsync(profileId, "login", timeout.Token);
                if (exitCode == 0)
                    return await WithServerAsync(profileId, server => ReadIdentityAsync(server), timeout.Token);

                // A repeated browser callback can fail after the first one saved a valid session.
                // Never accept stale credentials left by an earlier login attempt.
                timeout.Token.ThrowIfCancellationRequested();
                if (!File.Exists(auth) || File.GetLastWriteTimeUtc(auth) == previous)
                    throw new InvalidOperationException(LocalizationManager.Text("errors.codex_cli_login_failed"));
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
                throw new InvalidOperationException(LocalizationManager.Text("errors.codex_cli_login_failed"));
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
                string plan = String(limits, "planType") ?? identity.Plan;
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

        try
        {
            var file = new FileInfo(Path.Combine(GetProfileDirectory(profileId), "auth.json"));
            if (!file.Exists || file.LinkTarget != null || file.Length > 256 * 1024) return null;
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var auth = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            var tokens = Property(auth.RootElement, "tokens");
            string? id = String(tokens, "account_id");
            var parts = String(tokens, "id_token")?.Split('.', 3);
            if (string.IsNullOrEmpty(id) || parts is not { Length: 3 } ||
                parts[0].Length == 0 || parts[2].Length == 0 || parts[2].Contains('.')) return null;

            using var payload = JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(parts[1]));
            var claims = Property(payload.RootElement, "https://api.openai.com/auth");
            if (!email.Equals(String(payload.RootElement, "email"), StringComparison.OrdinalIgnoreCase) ||
                id != String(claims, "chatgpt_account_id") ||
                !plan.Equals(String(claims, "chatgpt_plan_type"), StringComparison.OrdinalIgnoreCase))
                return null;

            var value = Property(claims, "chatgpt_subscription_active_until");
            return value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var end) &&
                end > DateTimeOffset.UtcNow ? end : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or ArgumentException)
        {
            // Missing or partially rewritten credentials must not break usage refresh.
            return null;
        }
    }

    internal Task DeleteLocalProfileAsync(Guid profileId) =>
        WithProfileLockAsync(profileId, async () =>
        {
            // Windows can retain the CLI's working-directory handle briefly after process exit.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    await Task.Run(() => LocalAppData.DeleteProfile(profileId));
                    break;
                }
                catch (IOException ex) when (OperatingSystem.IsWindows() && attempt < 5 &&
                    (ex.HResult & 0xffff) is 32 or 33 or 145)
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
                    await RunCommandAsync(profileId, "logout", timeout.Token) != 0)
                    throw new InvalidOperationException(LocalizationManager.Text("errors.codex_cli_command"));
                return true;
            }, timeout.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException(LocalizationManager.Text("errors.codex_cli_timeout"));
        }
    }

    private static void CreateProfileDirectory(Guid profileId)
    {
        var path = GetProfileDirectory(profileId);
        if (OperatingSystem.IsMacCatalyst() || OperatingSystem.IsMacOS())
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else
            Directory.CreateDirectory(path);
    }

    private static string GetProfileDirectory(Guid profileId) =>
        LocalAppData.ProfileDirectory(profileId);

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
                server = new Server(Start(profileId, "app-server", "--listen", "stdio://")) { Token = token };
                await server.RequestAsync("initialize", new JsonObject
                {
                    ["clientInfo"] = new JsonObject
                    {
                        ["name"] = "ai_usage_monitor", ["title"] = "AIUsageMonitor", ["version"] = AppRelease.Version
                    }
                });
                await server.SendAsync("""{"method":"initialized"}""");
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

    private async Task<int> RunCommandAsync(Guid profileId, string command, CancellationToken token)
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

    private Process Start(Guid profileId, params string[] arguments)
    {
        var directory = GetProfileDirectory(profileId);
        if (!File.Exists(_executablePath))
            _executablePath = CodexExecutable.FindExecutable();
        var tempDirectory = Directory.CreateDirectory(Path.Combine(directory, "tmp")).FullName;
        var start = new ProcessStartInfo(_executablePath!)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8
        };

        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("cli_auth_credentials_store=file");
        if (OperatingSystem.IsMacCatalyst() || OperatingSystem.IsMacOS())
        {
            // npm launchers use /usr/bin/env node. Finder doesn't inherit a login shell's PATH.
            start.Environment["PATH"] = $"{Path.GetDirectoryName(_executablePath)}:/opt/homebrew/bin:/usr/local/bin:/usr/bin:/bin";
        }
        start.Environment["CODEX_HOME"] = directory;
        start.Environment["CODEX_SQLITE_HOME"] = directory;
        start.Environment["TEMP"] = tempDirectory;
        start.Environment["TMP"] = tempDirectory;
        start.Environment["TMPDIR"] = tempDirectory;
        start.Environment.Remove("CODEX_API_KEY");
        start.Environment.Remove("OPENAI_API_KEY");
        start.Environment.Remove("CODEX_ACCESS_TOKEN");

        var process = Process.Start(start) ?? throw new InvalidOperationException(
            LocalizationManager.Text("errors.codex_cli_command"));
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

    private sealed class Server(Process process) : IAsyncDisposable
    {
        internal CancellationToken Token { get; set; }
        internal bool HasExited => process.HasExited;

        public async ValueTask DisposeAsync()
        {
            try { await StopAsync(process); }
            finally { process.Dispose(); }
        }

        private int _requestId;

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
                if (result.ValueKind == JsonValueKind.Object)
                    return result.Clone();
                break;
            }

            throw new InvalidOperationException(LocalizationManager.Text("errors.codex_cli_command"));
        }
    }
}

internal sealed class CodexCliAuthenticationException(string messageKey)
    : InvalidOperationException(LocalizationManager.Text(messageKey))
{
}
