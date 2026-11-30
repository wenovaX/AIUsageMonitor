using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AIUsageMonitor.Localization;
using static AIUsageMonitor.Services.CodexApiService;

namespace AIUsageMonitor.Services;

internal sealed class CodexCliService
{
    internal sealed record Identity(string Email, string Plan);
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _profileLocks = new();
    private string? _executablePath;

    public async Task<Identity> LoginAsync(Guid profileId, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            return await WithProfileLockAsync(profileId, async () =>
            {
                Directory.CreateDirectory(GetProfileDirectory(profileId));
                await RunCommandAsync(profileId, "login", timeout.Token);
                return await WithServerAsync(profileId, server => ReadIdentityAsync(server), timeout.Token);
            }, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(LocalizationManager.Text("errors.codex_cli_timeout"));
        }
    }

    public async Task<CodexUsageResponse> ReadUsageAsync(Guid profileId, string expectedEmail, CancellationToken cancellationToken = default)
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
                    response = await server.RequestAsync("account/rateLimits/read", new { });
                }
                catch (CodexCliAuthenticationException)
                {
                    identity = await ReadIdentityAsync(server, refreshToken: true);
                    RequireEmail(identity, expectedEmail);
                    response = await server.RequestAsync("account/rateLimits/read", new { });
                }
                var limits = Property(response, "rateLimits");
                var credits = Property(limits, "credits");
                var balance = Property(credits, "balance");
                return new CodexUsageResponse
                {
                    PlanType = String(limits, "planType") ?? identity.Plan,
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
            }, timeout.Token), timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(LocalizationManager.Text("errors.codex_cli_timeout"));
        }
    }

    public async Task LogoutAsync(Guid profileId)
    {
        if (!Directory.Exists(GetProfileDirectory(profileId)))
            return;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await WithProfileLockAsync(profileId, async () =>
            {
                await RunCommandAsync(profileId, "logout", timeout.Token);
                return true;
            }, timeout.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException(LocalizationManager.Text("errors.codex_cli_timeout"));
        }
    }

    private static string GetProfileDirectory(Guid profileId) =>
        Path.Combine(AppDataPaths.DataDirectory, "codex-profiles", profileId.ToString("N"));

    private async Task<T> WithProfileLockAsync<T>(Guid profileId, Func<Task<T>> action, CancellationToken token)
    {
        var gate = _profileLocks.GetOrAdd(profileId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try
        {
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
        var response = await server.RequestAsync("account/read", new { refreshToken });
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

    private async Task<T> WithServerAsync<T>(Guid profileId, Func<Server, Task<T>> action, CancellationToken token)
    {
        using var process = Start(profileId, "app-server", "--listen", "stdio://");
        try
        {
            var server = new Server(process, token);
            await server.RequestAsync("initialize", new
            {
                clientInfo = new { name = "ai_usage_monitor", title = "AIUsageMonitor", version = AppRelease.Version }
            });
            await server.SendAsync("""{"method":"initialized"}""");
            return await action(server);
        }
        finally
        {
            await StopAsync(process);
        }
    }

    private async Task RunCommandAsync(Guid profileId, string command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = Start(profileId, command);
        try
        {
            _ = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0)
                throw new InvalidOperationException(LocalizationManager.Text("errors.codex_cli_command"));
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
            _executablePath = FindExecutable();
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

    private static string FindExecutable()
    {
        if (OperatingSystem.IsWindows())
        {
            var standalone = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "OpenAI", "Codex", "bin", "codex.exe");
            if (File.Exists(standalone))
                return standalone;

            foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                var path = entry.Trim().Trim('"');
                if (!Path.IsPathFullyQualified(path))
                    continue;
                var executable = Path.Combine(path, "codex.exe");
                if (File.Exists(executable))
                    return executable;
            }

#if WINDOWS
            try
            {
                var packages = new global::Windows.Management.Deployment.PackageManager();
                foreach (var package in packages.FindPackagesForUser("", "OpenAI.Codex_2p2nqsd0c76g0"))
                {
                    var executable = Path.Combine(package.InstalledLocation.Path, "app", "resources", "codex.exe");
                    if (File.Exists(executable))
                        return executable;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                // The native CLI can still be installed separately.
            }
#endif
        }

        throw new InvalidOperationException(LocalizationManager.Text("errors.codex_cli_missing"));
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

    private sealed class Server(Process process, CancellationToken token)
    {
        private int _requestId;

        public async Task SendAsync(string line)
        {
            await process.StandardInput.WriteLineAsync(line.AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
        }

        public async Task<JsonElement> RequestAsync(string method, object parameters)
        {
            var id = ++_requestId;
            await SendAsync(JsonSerializer.Serialize(new { id, method, @params = parameters }));
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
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
