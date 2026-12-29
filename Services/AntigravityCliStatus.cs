using System.Globalization;
using System.Text.Json;
using AIUsageMonitor.Models;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace AIUsageMonitor.Services;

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

        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = OperatingSystem.IsMacCatalyst() ? Path.GetTempPath() : Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("--version");
        start.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        start.Environment.Remove("GEMINI_API_KEY");
        start.Environment.Remove("GOOGLE_API_KEY");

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
        if (FindExecutable() is not { } executable) return null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { return await RunAsync(executable, null, timeout.Token, "login", "--status"); }
        catch (Exception ex) when (ex is OperationCanceledException or Win32Exception or IOException or InvalidOperationException) { return null; }
    }

    internal static async Task<IReadOnlyList<ModelQuotaInfo>> ReadUsageAsync(
        string? email, CancellationToken cancellationToken, Task<string?>? batchLogin = null)
    {
        if (string.IsNullOrWhiteSpace(email) || FindExecutable() is not { } executable)
            return [];

        if (batchLogin is not null && !MatchesAccount(await batchLogin.WaitAsync(cancellationToken), email))
            return [];

        return await ReadVerifiedUsageAsync(executable, null, email, cancellationToken);
    }

    internal static async Task<IReadOnlyList<ModelQuotaInfo>> ReadVerifiedUsageAsync(
        string executable, string? home, string email, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var before = await RunAsync(executable, home, deadline.Token, "login", "--status");
            if (!MatchesAccount(before, email))
                return [];

            var output = await RunAsync(executable, home, deadline.Token, "usage", "--json");
            if (output is null)
                return [];

            var after = await RunAsync(executable, home, deadline.Token, "login", "--status");
            if (!MatchesAccount(after, email))
                return [];

            return ParseUsage(output);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or JsonException)
        {
            return [];
        }
    }

    internal static bool IsWindowQuota(ModelQuotaInfo quota) =>
        quota.ModelId is ("agy-gemini" or "agy-external") &&
        quota.WindowDurationSeconds is QuotaWindows.FiveHourWindow or QuotaWindows.WeeklyWindow;

    internal static IReadOnlyList<ModelQuotaInfo> ParseUsage(string output)
    {
        using var json = JsonDocument.Parse(output);
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("response", out var response) ||
            response.ValueKind != JsonValueKind.String)
            return [];

        var quotas = new Dictionary<(string SourceGroup, int Window), ModelQuotaInfo>();
        var rows = response.GetString().AsSpan();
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

            // CLI wording can change or add model families. Keep the workspace's
            // Gemini / external split without whitelisting exact display strings.
            string sourceGroup = line[cells[0]].Trim().ToString();
            string normalizedGroup = Regex.Replace(sourceGroup, "[^a-z0-9]", "", RegexOptions.IgnoreCase);
            if (normalizedGroup.Length == 0) continue;
            bool gemini = normalizedGroup.Contains("gemini", StringComparison.OrdinalIgnoreCase) &&
                !normalizedGroup.Contains("nongemini", StringComparison.OrdinalIgnoreCase);
            quotas[(sourceGroup, window)] = new ModelQuotaInfo
            {
                ModelId = gemini ? "agy-gemini" : "agy-external",
                display_name = sourceGroup,
                WindowDurationSeconds = window,
                percentage = percentage,
                Disabled = disabled,
                ResetAt = DateTimeOffset.TryParse(line[cells[3]], CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var reset) ? reset : null
            };
        }
        return quotas.Values.ToArray();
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

    internal static async Task<string?> RunAsync(string executable, string? home, CancellationToken token, params string[] args)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = OperatingSystem.IsMacCatalyst() ? Path.GetTempPath() : Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        start.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        start.Environment.Remove("GEMINI_API_KEY");
        start.Environment.Remove("GOOGLE_API_KEY");
        start.Environment.Remove("AGY_ADC_AUTH");

        if (home is not null)
        {
            start.WorkingDirectory = home;
            start.Environment["HOME"] = home;
            var temp = Directory.CreateDirectory(Path.Combine(home, "tmp")).FullName;
            start.Environment["TMPDIR"] = start.Environment["TMP"] = start.Environment["TEMP"] = temp;
            start.Environment["AGY_CLI_FORCE_FILE_TOKEN_STORAGE"] = "1";
            start.Environment["XDG_CONFIG_HOME"] = Path.Combine(home, ".config");
            start.Environment["XDG_DATA_HOME"] = Path.Combine(home, ".local", "share");
            start.Environment["XDG_CACHE_HOME"] = Path.Combine(home, ".cache");
            start.Environment.Remove("GOOGLE_APPLICATION_CREDENTIALS");
        }
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start);
        if (process is null)
            return null;

        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(token);
            var stderr = process.StandardError.ReadToEndAsync(token);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(token));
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

    internal static string? FindExecutable()
    {
#if MACCATALYST
        var bundled = Path.Combine(Foundation.NSBundle.MainBundle.BundlePath, "Contents", "Helpers", "agy");
        if (File.Exists(bundled)) return bundled;
#endif
        if (OperatingSystem.IsMacCatalyst() || OperatingSystem.IsMacOS())
        {
            string[] paths = ["/opt/homebrew/bin", "/usr/local/bin",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin")];
            foreach (var directory in paths.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)))
            {
                if (!Path.IsPathFullyQualified(directory)) continue;
                var binary = Path.Combine(directory, "agy");
                if (File.Exists(binary)) return binary;
            }
            return null;
        }
        if (!OperatingSystem.IsWindows()) return null;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] knownDirectories =
        [
            Path.Combine(local, "agy", "bin"),
            Path.Combine(profile, ".gemini", "bin"),
            Path.Combine(local, "Microsoft", "WinGet", "Links"),
            Path.Combine(programFiles, "Google", "antigravity-cli")
        ];
        foreach (string directory in knownDirectories.Concat(PathDirectories()))
        {
            if (!Path.IsPathFullyQualified(directory))
                continue;
            var candidate = Path.Combine(directory, "agy.exe");
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private static IEnumerable<string> PathDirectories()
    {
        foreach (var scope in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
        {
            var path = Environment.GetEnvironmentVariable("Path", scope) ?? "";
            foreach (string entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                yield return Environment.ExpandEnvironmentVariables(entry.Trim().Trim('"'));
        }
    }
}
