using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

// Account operations run under the same refresh-coordinator key as refresh and removal.
// Only a successfully verified login can replace the active home.
internal sealed class AntigravityProfiles(string dataDirectory, string? executable = null)
{
#if MACCATALYST
    internal static AntigravityProfiles Current { get; } = new(AppDataPaths.DataDirectory);
#endif
    private readonly string _root = Path.Combine(dataDirectory, "agy-profiles");

    private string AccountDirectory(string id)
    {
        var directory = Path.Combine(_root, Guid.Parse(id).ToString("N"));
        var parent = Directory.GetParent(dataDirectory);
        foreach (var path in new[] { parent?.Parent?.FullName, parent?.FullName, dataDirectory, _root, directory }.OfType<string>())
            if (new DirectoryInfo(path).LinkTarget != null)
                throw new IOException("Unexpected agy profile link.");
        return directory;
    }

    private static string Home(string directory, Guid key)
    {
        var path = Path.Combine(directory, key.ToString("N"));
        if (new DirectoryInfo(path).LinkTarget != null)
            throw new IOException("Unexpected agy home link.");
        return path;
    }

    private static string Marker(string directory)
    {
        var path = Path.Combine(directory, "current");
        if (new FileInfo(path).LinkTarget != null)
            throw new IOException("Unexpected agy profile marker.");
        return path;
    }

    internal bool IsLinked(string id) => Guid.TryParse(id, out var key) &&
        File.Exists(Path.Combine(_root, key.ToString("N"), "current"));

    private static string? ActiveHome(string directory)
    {
        var marker = Marker(directory);
        return File.Exists(marker) ? Home(directory, Guid.ParseExact(File.ReadAllText(marker), "N")) : null;
    }

    // Only the last stage, never CLI output, email, credentials, or an OAuth URL.
    internal void RecordStage(string id, string stage)
    {
        try
        {
            var directory = AccountDirectory(id);
            if (!Directory.Exists(directory)) return;
            var path = Path.Combine(directory, "last-connection");
            if (new FileInfo(path).LinkTarget == null)
                File.WriteAllText(path, stage);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { }
    }

    internal Task ConnectAsync(string id, string email, CancellationToken token) =>
        ConnectCoreAsync(id, email, null, token);

    // For account addition the verified CLI identity determines the destination.
    // Never use an email as a path or replace an existing profile before verification.
    internal async Task<(string Id, string Email)> EnrollAsync(
        Func<string, string?> findAccount, CancellationToken token)
    {
        var stagingId = Guid.NewGuid().ToString();
        try { return await ConnectCoreAsync(stagingId, null, findAccount, token); }
        finally { if (!IsLinked(stagingId)) Remove(stagingId); }
    }

    private async Task<(string Id, string Email)> ConnectCoreAsync(string id, string? expectedEmail,
        Func<string, string?>? findAccount, CancellationToken token)
    {
        var binary = executable ?? AntigravityCliStatus.FindExecutable() ?? throw new FileNotFoundException();
        var directory = AccountDirectory(id);

        var key = Guid.NewGuid();
        var candidate = Home(directory, key);
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Directory.CreateDirectory(candidate, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        RecordStage(id, "checking-empty-profile");
        bool committed = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var ct = timeout.Token;
            if (await AntigravityCliStatus.RunAsync(binary, candidate, ct, "login", "--status") != null)
                throw new InvalidOperationException("New agy profile already signed in.");
            RecordStage(id, "browser-login");
            var email = await SignInAsync(binary, candidate, ct);
            if (expectedEmail != null && !string.Equals(expectedEmail.Trim(), email, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("agy account mismatch.");
            ct.ThrowIfCancellationRequested();
            if (findAccount?.Invoke(email) is { } existingId)
            {
                id = existingId;
                directory = AccountDirectory(id);
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var destination = Home(directory, key);
                Directory.Move(candidate, destination);
                candidate = destination;
            }
            var previous = ActiveHome(directory);
            RecordStage(id, "identity-verified");
            // A quota request can fail independently of OAuth. Commit the verified home
            // before any quota request so that refresh can retry without another login.
            ct.ThrowIfCancellationRequested();
            var pending = Path.Combine(directory, key.ToString("N") + ".tmp");
            try
            {
                await File.WriteAllTextAsync(pending, key.ToString("N"), ct);
                ct.ThrowIfCancellationRequested();
                File.Move(pending, Marker(directory), overwrite: true);
                committed = true;
                RecordStage(id, "profile-saved");
            }
            finally { File.Delete(pending); }
            if (previous != null && Directory.Exists(previous)) Directory.Delete(previous, true);
            return (id, email);
        }
        finally
        {
            if (!committed && Directory.Exists(candidate)) Directory.Delete(candidate, true);
        }
    }

    private static async Task<string> SignInAsync(string binary, string home, CancellationToken token)
    {
        using var stopLogin = CancellationTokenSource.CreateLinkedTokenSource(token);
        var login = AntigravityCliStatus.RunAsync(binary, home, stopLogin.Token, "login");
        try
        {
            // Browser sign-in can persist credentials before the interactive CLI exits.
            // Only an independent CLI process in this exact home can confirm persistence.
            while (await Task.WhenAny(login, Task.Delay(3000, token)) != login)
            {
                token.ThrowIfCancellationRequested();
                if (await AntigravityCliStatus.RunAsync(binary, home, token, "login", "--status") != null)
                    break;
            }
        }
        finally
        {
            stopLogin.Cancel();
            try { await login; }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        }

        // Check again after exit, including non-zero exits and delayed file writes.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) await Task.Delay(500 * attempt, token);
            var status = await AntigravityCliStatus.RunAsync(binary, home, token, "login", "--status");
            if (AntigravityCliStatus.SignedInEmail(status) is { } email) return email;
            if (!string.IsNullOrWhiteSpace(status))
                throw new InvalidDataException("agy account mismatch.");
        }
        throw new UnauthorizedAccessException("No persisted agy sign-in.");
    }

    internal async Task<IReadOnlyList<ModelQuotaInfo>> ReadAsync(string id, string email, CancellationToken token)
    {
        var home = ActiveHome(AccountDirectory(id));
        if (home == null || !Directory.Exists(home)) throw new DirectoryNotFoundException();
        var binary = executable ?? AntigravityCliStatus.FindExecutable() ?? throw new FileNotFoundException();
        var usage = await AntigravityCliStatus.ReadVerifiedUsageAsync(binary, home, email, token);
        if (!usage.Any(q => q.ModelId == "agy-gemini" && AntigravityCliStatus.IsWindowQuota(q)))
            throw new InvalidOperationException("agy usage unavailable.");
        return usage;
    }

    internal void Remove(string id)
    {
        if (!Guid.TryParse(id, out _)) return;
        var directory = AccountDirectory(id);
        try { Directory.Delete(directory, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }
}
