using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIUsageMonitor.Models;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.PlatformImplementations;

namespace AIUsageMonitor.Services;

// Deliberately exclude the CLI output, account identifier and file paths.
internal sealed class AgyAuthenticationException() : InvalidOperationException("The agy profile needs to be reconnected.");

internal readonly record struct AgyUsageSnapshot(IReadOnlyList<ModelQuotaInfo> Quotas, double? Credits = null);

internal static class AntigravityCliStatus
{
    internal const string InstallGuide = "https://antigravity.google/docs/getting-started/?tab=cli#download-and-install";

    // A located executable with a null version could not be queried successfully.
    internal readonly record struct Result(bool Found, string? Version);

    internal static Task<Result> CheckAsync() => Task.Run(CheckInstalledCliAsync);

    private static async Task<Result> CheckInstalledCliAsync()
    {
        if (FindExecutable() is not { } executable)
            return new(false, null);

        var start = CliProcess.Antigravity(CliPlatform.Current, executable, null, AgyCommand.Version);

        try
        {
            using var process = Process.Start(start);
            if (process is null)
                return new(true, null);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
                await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(timeout.Token));
                if (process.ExitCode != 0)
                    return new(true, null);

                var version = Regex.Match(await stdout + "\n" + await stderr,
                    @"\bv?\d+\.\d+\.\d+(?:[-+][\w.+-]+)?\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
                return new(true, version.Success ? version.Value : null);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                return new(true, null);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return new(true, null);
        }
    }

    internal static async Task<string?> ReadLoginStatusAsync()
    {
        if (!CliPlatform.Current.AllowsSharedAgyLogin || FindExecutable() is not { } executable) return null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { return await RunAsync(executable, null, timeout.Token, AgyCommand.Status); }
        catch (Exception ex) when (ex is OperationCanceledException or Win32Exception or IOException or InvalidOperationException) { return null; }
    }

    internal static async Task<AgyUsageSnapshot> ReadUsageAsync(
        string? email, CancellationToken cancellationToken, Task<string?>? batchLogin = null, AntigravityTiming? timing = null,
        Func<Task<bool>>? requestCredits = null)
    {
        if (!CliPlatform.Current.AllowsSharedAgyLogin || string.IsNullOrWhiteSpace(email))
            return NoUsage(timing, AgyOutcome.Skipped);

        if (batchLogin is not null)
        {
            var status = await batchLogin.WaitAsync(cancellationToken);
            if (SignedInEmail(status) is not { } active)
                return NoUsage(timing, AgyOutcome.Missing);
            if (!string.Equals(active, email.Trim(), StringComparison.OrdinalIgnoreCase))
                return NoUsage(timing, AgyOutcome.Skipped);
        }

        if (FindExecutable() is not { } executable) return NoUsage(timing, AgyOutcome.Missing);
        return await ReadVerifiedUsageAsync(executable, null, email, cancellationToken, timing, requestCredits);
    }

    private static AgyUsageSnapshot NoUsage(AntigravityTiming? timing, AgyOutcome reason)
    {
        timing?.Cli = reason;
        return new([]);
    }

    internal static async Task<AgyUsageSnapshot> ReadVerifiedUsageAsync(
        string executable, string? home, string email, CancellationToken cancellationToken, AntigravityTiming? timing = null,
        Func<Task<bool>>? requestCredits = null)
    {
        var started = Stopwatch.GetTimestamp();
        var budget = TimeSpan.FromSeconds(10);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(budget);
        try
        {
            if (!await CheckIdentityAsync(executable, home, email, deadline.Token, timing))
                return new([]);

            // Both commands must finish inside the same pair of identity checks.
            // Waiting for Google's plan must never postpone the start of usage.
            // Reserve at least three seconds for the closing identity check. Slow
            // profiles need the duration of the first check plus process cleanup.
            var reserve = Stopwatch.GetElapsedTime(started) + TimeSpan.FromMilliseconds(500);
            var creditCutoff = budget - (reserve > TimeSpan.FromSeconds(3) ? reserve : TimeSpan.FromSeconds(3));
            var usage = RunUsageAsync();
            double? balance = null;
            var remaining = creditCutoff - Stopwatch.GetElapsedTime(started);
            if (requestCredits != null && remaining > TimeSpan.Zero)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                limit.CancelAfter(remaining);
                var credits = ReadOptionalCreditsAsync(executable, home, requestCredits, timing, limit.Token, deadline.Token);
                await Task.WhenAny(usage, credits).ConfigureAwait(false);
                if (!credits.IsCompleted)
                {
                    // Give a parallel balance a small head start over cancellation,
                    // but never move its original deadline later.
                    var grace = TimeSpan.FromMilliseconds(1800);
                    if (!usage.IsCompletedSuccessfully || usage.Result == null) limit.Cancel();
                    else if (creditCutoff - Stopwatch.GetElapsedTime(started) > grace) limit.CancelAfter(grace);
                }
                // Drain both processes before the last identity check, even on failure.
                await Task.WhenAll(usage, credits).ConfigureAwait(false);
                balance = await credits.ConfigureAwait(false);
            }
            var output = await usage.ConfigureAwait(false);
            if (output is null)
                return NoUsage(timing, AgyOutcome.Failed);

            if (!await CheckIdentityAsync(executable, home, email, deadline.Token, timing))
                return new([]);

            var rows = ParseUsage(output);
            timing?.Cli = rows.Count == 0 ? AgyOutcome.Missing : AgyOutcome.Ok;
            return new(rows, rows.Count > 0 ? balance : null);

            async Task<string?> RunUsageAsync()
            {
                using var measure = timing?.Measure(AgyStage.Usage);
                return await RunAsync(executable, home, deadline.Token, AgyCommand.Usage, checkAuth: true)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return NoUsage(timing, AgyOutcome.Timeout);
        }
        catch (AgyAuthenticationException)
        {
            timing?.Cli = AgyOutcome.AuthRequired;
            throw;
        }
        catch (JsonException) { return NoUsage(timing, AgyOutcome.Invalid); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return NoUsage(timing, AgyOutcome.Failed);
        }
    }

    // Only use the built-in command on a CLI version whose print mode supports it.
    // An unsupported slash command must never become a free-form prompt.
    private static async Task<double?> ReadOptionalCreditsAsync(string executable, string? home,
        Func<Task<bool>> requestCredits, AntigravityTiming? timing, CancellationToken limit, CancellationToken deadline)
    {
        try
        {
            if (!await requestCredits().WaitAsync(limit).ConfigureAwait(false)) return null;
            using var measure = timing?.Measure(AgyStage.Credits);
            var version = await RunAsync(executable, home, limit, AgyCommand.Version).ConfigureAwait(false);
            var match = Regex.Match(version ?? "", @"\bv?(\d+\.\d+\.\d+)\b", RegexOptions.CultureInvariant);
            if (!Version.TryParse(match.Groups[1].Value, out var parsed) || parsed.Major != 1 || parsed < new Version(1, 6, 4))
                return null;

            var output = await RunAsync(executable, home, limit, AgyCommand.Credits).ConfigureAwait(false);
            if (output == null)
            {
                timing?.Credits = AgyOutcome.Failed;
                return null;
            }
            var balance = ParseCredits(output);
            if (!balance.HasValue) timing?.Credits = AgyOutcome.Invalid;
            return balance;
        }
        catch (OperationCanceledException) when (!deadline.IsCancellationRequested)
        {
            // If Google is still fetching the plan, it still owns the credit outcome.
            if (timing?[AgyStage.Credits] >= 0) timing.Credits = AgyOutcome.Timeout;
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            timing?.Credits = AgyOutcome.Failed;
            return null;
        }
    }

    // agy 1.6.4 emits uppercase SUCCESS for both commands.
    private static bool IsSuccess(JsonElement status) =>
        status.ValueKind == JsonValueKind.String &&
        string.Equals(status.GetString(), "success", StringComparison.OrdinalIgnoreCase);

    internal static double? ParseCredits(string output)
    {
        try
        {
            using var json = JsonDocument.Parse(output, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("status", out var status) && IsSuccess(status) &&
                root.TryGetProperty("num_turns", out var turns) && turns.ValueKind == JsonValueKind.Number &&
                turns.TryGetInt32(out var count) && count == 0 &&
                root.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.Object &&
                command.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.ValueEquals("credits") &&
                command.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty("remaining_credits", out var amount) && amount.ValueKind == JsonValueKind.Number &&
                amount.TryGetDouble(out var value) && double.IsFinite(value) && value >= 0)
                return value;
        }
        catch (JsonException) { }
        return null;
    }

    internal static bool IsWindowQuota(ModelQuotaInfo quota) =>
        quota.ModelId is ("agy-gemini" or "agy-external") &&
        quota.WindowDurationSeconds is QuotaWindows.FiveHourWindow or QuotaWindows.WeeklyWindow;

    internal static IReadOnlyList<ModelQuotaInfo> ParseUsage(string output)
    {
        using var json = JsonDocument.Parse(output);
        var root = json.RootElement;
        var command = Field(root, "command");
        if (root.ValueKind != JsonValueKind.Object ||
            (root.TryGetProperty("status", out var status) && !IsSuccess(status)) ||
            Text(Field(command, "name")) is not (null or "usage"))
            return [];

        var quotas = new Dictionary<(string SourceGroup, int Window), (ModelQuotaInfo Reading, bool Structured)>();
        var groups = Field(Field(command, "data"), "groups");
        if (groups.ValueKind == JsonValueKind.Array)
        {
            foreach (var group in groups.EnumerateArray())
            {
                var sourceGroup = Text(Field(group, "name"))?.Trim();
                var buckets = Field(group, "buckets");
                if (string.IsNullOrEmpty(sourceGroup) || buckets.ValueKind != JsonValueKind.Array) continue;
                foreach (var bucket in buckets.EnumerateArray())
                {
                    int window = Text(Field(bucket, "window")) switch
                    {
                        "5h" => QuotaWindows.FiveHourWindow,
                        "weekly" => QuotaWindows.WeeklyWindow,
                        _ => 0
                    };
                    if (window == 0) continue;

                    // Missing or malformed balances must never become zero. Keep
                    // the exact fraction even when the CLI rounds it to 0% in text.
                    bool disabled = Field(bucket, "disabled").ValueKind == JsonValueKind.True;
                    var remaining = Field(bucket, "remaining_fraction");
                    double fraction = 0;
                    if (!disabled && (remaining.ValueKind != JsonValueKind.Number ||
                        !remaining.TryGetDouble(out fraction) || fraction is not (>= 0 and <= 1))) continue;
                    Add(sourceGroup, window, (int)Math.Round(fraction * 100), disabled,
                        Text(Field(bucket, "reset_time")).AsSpan(), structured: true, disabled ? null : fraction);
                }
            }
        }

        // Older CLIs only expose response. Fill gaps per group and period when
        // just part of a structured response is unavailable.
        var rows = Text(Field(root, "response")).AsSpan();
        // A fifth slot distinguishes an extra column from a valid, possibly empty reset.
        Span<Range> cells = stackalloc Range[5];
        foreach (var row in rows.Split('\n'))
        {
            var line = rows[row].TrimEnd('\r');
            if (line.Split(cells, '\t') != 4)
                continue;

            int window = line[cells[1]].Trim() switch
            {
                "Five Hour Limit Remaining" => QuotaWindows.FiveHourWindow,
                "Weekly Limit Remaining" => QuotaWindows.WeeklyWindow,
                _ => 0
            };
            var remaining = line[cells[2]].Trim();
            bool disabled = remaining.Equals("disabled", StringComparison.OrdinalIgnoreCase);
            int percentage = 0;
            if (window == 0 || (!disabled && (!remaining.EndsWith('%') ||
                !int.TryParse(remaining[..^1], NumberStyles.None,
                    CultureInfo.InvariantCulture, out percentage) || percentage is < 0 or > 100)))
                continue;

            Add(line[cells[0]].Trim().ToString(), window, percentage, disabled, line[cells[3]], structured: false);
        }
        return quotas.Values.Select(value => value.Reading).ToArray();

        static JsonElement Field(JsonElement parent, string name) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

        static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        void Add(string sourceGroup, int window, int percentage, bool disabled, ReadOnlySpan<char> resetText,
            bool structured, double? fraction = null)
        {
            var key = (sourceGroup, window);
            bool exists = quotas.TryGetValue(key, out var previous);
            if (exists && !structured && previous.Structured) return;

            string normalizedGroup = Regex.Replace(sourceGroup, "[^a-z0-9]", "", RegexOptions.IgnoreCase);
            if (normalizedGroup.Length == 0) return;
            bool gemini = normalizedGroup.Contains("gemini", StringComparison.OrdinalIgnoreCase) &&
                !normalizedGroup.Contains("nongemini", StringComparison.OrdinalIgnoreCase);
            var reading = new ModelQuotaInfo
            {
                ModelId = gemini ? "agy-gemini" : "agy-external",
                display_name = sourceGroup,
                WindowDurationSeconds = window,
                percentage = percentage,
                RemainingFraction = fraction,
                Disabled = disabled,
                ResetAt = DateTimeOffset.TryParse(resetText, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var reset) ? reset : null
            };
            if (!exists || reading.IsPreferredTo(previous.Reading))
                quotas[key] = (reading, structured);
        }
    }

    internal static string? SignedInEmail(string? status)
    {
        const string prefix = "Signed in as ", suffix = " (Google OAuth).";
        var line = status?.Trim();
        if (line is null || line.Length <= prefix.Length + suffix.Length ||
            !line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !line.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return null;

        var email = line[prefix.Length..^suffix.Length];
        return !email.Any(char.IsWhiteSpace) && System.Net.Mail.MailAddress.TryCreate(email, out var address)
            && address.Address == email ? email : null;
    }

    internal static bool MatchesAccount(string? status, string email) =>
        !string.IsNullOrWhiteSpace(email) &&
        string.Equals(SignedInEmail(status), email.Trim(), StringComparison.OrdinalIgnoreCase);

    internal static async Task<bool> CheckIdentityAsync(string executable, string? home, string email, CancellationToken token,
        AntigravityTiming? timing = null)
    {
        var status = await RunAsync(executable, home, token, AgyCommand.Status, checkAuth: true);
        if (string.IsNullOrWhiteSpace(email) || SignedInEmail(status) is not { } actual)
        {
            timing?.Cli = status == null ? AgyOutcome.Failed : AgyOutcome.Invalid;
            return false;
        }
        if (string.Equals(actual, email.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        if (OperatingSystem.IsWindows() && home != null) throw new AgyAuthenticationException();
        timing?.Cli = AgyOutcome.Mismatch;
        return false;
    }

    // A failed process or empty usage is not proof of an expired session. Only
    // accept explicit sign-out / credential responses from private CLI probes.
    private static bool IsAuthenticationError(string output)
    {
        var message = output.Trim();
        if (message.StartsWith("Error:", StringComparison.OrdinalIgnoreCase)) message = message[6..].TrimStart();
        if (message.Length == 0) return false;
        if (message[0] == '{')
        {
            if (!message.Contains("\"error\"", StringComparison.Ordinal)) return false;
            try
            {
                using var json = JsonDocument.Parse(message);
                if (!json.RootElement.TryGetProperty("error", out var error)) return false;
                return error.ValueKind == JsonValueKind.String && error.GetString() == "invalid_grant" ||
                    error.ValueKind == JsonValueKind.Object && error.TryGetProperty("status", out var status) &&
                    status.ValueKind == JsonValueKind.String && status.GetString() == "UNAUTHENTICATED";
            }
            catch (JsonException) { return false; }
        }
        return message.TrimEnd('.').ToLowerInvariant() is
            "not signed in; run 'agy.exe login' to sign in" or "not signed in; run 'agy login' to sign in" or
            "not signed in" or "not logged in" or "signed out" or "invalid_grant" or
            "token has been expired or revoked" or "refresh token expired";
    }

    internal static async Task<string?> RunAsync(string executable, string? home, CancellationToken token,
        AgyCommand command, bool checkAuth = false)
    {
        var start = CliProcess.Antigravity(CliPlatform.Current, executable, home, command);
        return await RunProcessAsync(start, token, checkAuth && home != null);
    }

    internal static async Task<string?> RunProcessAsync(ProcessStartInfo start, CancellationToken token, bool checkAuth = false)
    {
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start);
        if (process is null)
            return null;

        try
        {
            if (start.RedirectStandardInput) process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync(token);
            var stderr = process.StandardError.ReadToEndAsync(token);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(token));
            if (checkAuth && OperatingSystem.IsWindows())
            {
                token.ThrowIfCancellationRequested();
                if ((process.ExitCode != 0 && IsAuthenticationError(await stderr)) ||
                    IsAuthenticationError(await stdout))
                    throw new AgyAuthenticationException();
            }
            return process.ExitCode == 0 ? await stdout : null;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (PlatformNotSupportedException) { process.Kill(); }
                await process.WaitForExitAsync();
            }
            throw;
        }
    }

    internal static string? FindExecutable() => CliPlatform.Current.FindExecutable(CliTool.Antigravity);
}
