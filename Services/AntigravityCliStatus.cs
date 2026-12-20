using System.Globalization;
using System.Text.Json;
using AIUsageMonitor.Models;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace AIUsageMonitor.Services;

internal static class AntigravityCliStatus
{
    // A located executable with a null version could not be queried successfully.
    internal readonly record struct Result(bool Found, string? Version);

    internal static Task<Result> CheckAsync() => Task.Run(CheckInstalledCliAsync);

    private static async Task<Result> CheckInstalledCliAsync()
    {
        if (!OperatingSystem.IsWindows() || FindExecutable() is not { } executable)
            return new(false, null);

        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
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
        try { return await RunAsync(executable, timeout.Token, "login", "--status"); }
        catch (Exception ex) when (ex is OperationCanceledException or Win32Exception or IOException or InvalidOperationException) { return null; }
    }

    internal static async Task<IReadOnlyList<ModelQuotaInfo>> ReadUsageAsync(
        string? email, CancellationToken cancellationToken, Task<string?>? batchLogin = null)
    {
        if (string.IsNullOrWhiteSpace(email) || FindExecutable() is not { } executable)
            return [];

        if (batchLogin is not null && !MatchesAccount(await batchLogin.WaitAsync(cancellationToken), email))
            return [];

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var before = await RunAsync(executable, deadline.Token, "login", "--status");
            if (!MatchesAccount(before, email))
                return [];

            var output = await RunAsync(executable, deadline.Token, "usage", "--json");
            if (output is null)
                return [];

            var after = await RunAsync(executable, deadline.Token, "login", "--status");
            if (!MatchesAccount(after, email))
                return [];

            using var json = JsonDocument.Parse(output);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("response", out var response) ||
                response.ValueKind != JsonValueKind.String)
                return [];

            var quotas = new Dictionary<(string SourceGroup, int Window), ModelQuotaInfo>();
            foreach (string line in response.GetString()!.Split('\n'))
            {
                var cells = line.TrimEnd('\r').Split('\t');
                if (cells.Length != 4)
                    continue;

                string sourceGroup = cells[0].Trim();
                // CLI wording can change or add model families. Keep the workspace's
                // Gemini / external split without whitelisting exact display strings.
                string normalizedGroup = Regex.Replace(sourceGroup, "[^a-z0-9]", "", RegexOptions.IgnoreCase);
                string? family = string.IsNullOrWhiteSpace(normalizedGroup)
                    ? null
                    : normalizedGroup.Contains("gemini", StringComparison.OrdinalIgnoreCase) &&
                      !normalizedGroup.Contains("nongemini", StringComparison.OrdinalIgnoreCase)
                        ? "gemini" : "external";
                int window = cells[1].Trim() switch
                {
                    "Five Hour Limit Remaining" => 18000,
                    "Weekly Limit Remaining" => 604800,
                    _ => 0
                };
                var remaining = cells[2].Trim();
                bool disabled = string.Equals(remaining, "disabled", StringComparison.OrdinalIgnoreCase);
                int percentage = 0;
                if (family is null || window == 0 || (!disabled && (!remaining.EndsWith('%') ||
                    !int.TryParse(remaining.AsSpan(0, remaining.Length - 1), NumberStyles.None,
                        CultureInfo.InvariantCulture, out percentage) || percentage is < 0 or > 100)))
                    continue;

                quotas[(sourceGroup, window)] = new ModelQuotaInfo
                {
                    ModelId = $"agy-{family}",
                    display_name = sourceGroup,
                    WindowDurationSeconds = window,
                    percentage = percentage,
                    Disabled = disabled,
                    ResetAt = DateTimeOffset.TryParse(cells[3], CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var reset) ? reset : null
                };
            }
            return quotas.Values.ToArray();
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

    private static bool MatchesAccount(string? status, string email) =>
        string.Equals(status?.Trim(), $"Signed in as {email.Trim()} (Google OAuth).",
            StringComparison.OrdinalIgnoreCase);

    private static async Task<string?> RunAsync(string executable, CancellationToken token, params string[] args)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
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
                process.Kill(entireProcessTree: true);
            throw;
        }
    }

    private static string? FindExecutable()
    {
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
