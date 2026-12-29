using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.PlatformImplementations;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

// Account operations run under the same refresh-coordinator key as refresh and removal.
// Only a successfully verified login can replace the active home.
internal sealed class AntigravityProfiles(string dataDirectory, string? executable = null)
{
#if MACCATALYST || MAC_PERSONAL || WINDOWS_PROJECTS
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

    internal bool IsLinked(string id)
    {
        if (!Guid.TryParse(id, out _)) return false;
        try { return ActiveHome(AccountDirectory(id)) != null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // Unlike the UI's IsLinked, this also recognizes damaged private profiles.
    // They must never silently fall back to a different, shared CLI login.
    internal bool HasPrivateProfile(string id)
    {
        if (!Guid.TryParse(id, out _)) return false;
        try
        {
            var directory = AccountDirectory(id);
            return Path.Exists(Marker(directory)) || Directory.EnumerateDirectories(directory)
                .Any(path => Guid.TryParseExact(Path.GetFileName(path), "N", out _));
        }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    // Launch and refresh must distinguish missing credentials from inaccessible storage.
    internal string? CheckedHome(string id) => ActiveHome(AccountDirectory(id), verify: true);

    private static string? ActiveHome(string directory, bool verify = false)
    {
        // A torn marker is an unlinked account. Never guess which of the previous
        // generations owns the login, and never discard them when repairing it.
        var marker = new FileInfo(Marker(directory));
        bool check = verify && OperatingSystem.IsWindows();
        if (!check && !marker.Exists) return null;
        Guid key;
        try
        {
            if (marker.Length is < 32 or > 128 ||
                !Guid.TryParseExact(File.ReadAllText(marker.FullName), "N", out key) || key == Guid.Empty)
                return check ? throw new AgyAuthenticationException() : null;
        }
        catch (FileNotFoundException) when (check)
        {
            // An empty directory after a cancelled first link is not a lost login.
            foreach (var path in Directory.EnumerateDirectories(directory))
                if (Guid.TryParseExact(Path.GetFileName(path), "N", out var generation) &&
                    TerminalLogin(Home(directory, generation)).Exists)
                    throw new AgyAuthenticationException();
            return null;
        }
        catch (DirectoryNotFoundException) when (check) { return null; }
        var home = Home(directory, key);
        if (!check) return Directory.Exists(home) ? home : null;
        // Length preserves access and sharing errors that FileInfo.Exists would mask.
        try
        {
            if (TerminalLogin(home).Length == 0) throw new AgyAuthenticationException();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new AgyAuthenticationException();
        }
        return home;
    }

#if MAC_PERSONAL || WINDOWS_PROJECTS
    internal string? CurrentHome(string id) => ActiveHome(AccountDirectory(id));

    // Terminal can outlive the app and its generation can outlive "current".
    // A lock in any generation must still prevent deletion, reset or relink.
    private bool AnyGeneration(string id, Func<string, bool> probe)
    {
        var directory = AccountDirectory(id);
        try
        {
            foreach (var path in Directory.EnumerateDirectories(directory))
            {
                if (!Guid.TryParseExact(Path.GetFileName(path), "N", out _)) continue;
                if (new DirectoryInfo(path).LinkTarget != null) throw new IOException("Unexpected agy home link.");
                if (probe(path)) return true;
            }
        }
        catch (DirectoryNotFoundException) when (!Directory.Exists(directory)) { }
        return false;
    }

    internal bool HasHistory(string id) => Guid.TryParse(id, out _) && AnyGeneration(id, TerminalSessions.HasMarker);

    internal bool IsBusy(string id)
    {
        if (!Guid.TryParse(id, out _)) return false;
        try { return AnyGeneration(id, TerminalSessions.IsHomeBusy); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { return true; }
    }

    internal bool AnyBusy
    {
        get
        {
            try { return Directory.EnumerateDirectories(_root).Any(path => IsBusy(Path.GetFileName(path))); }
            catch (DirectoryNotFoundException) { return false; }
        }
    }

    internal void RequireIdle(string id)
    {
        if (IsBusy(id)) throw new TerminalBusyException();
    }
#endif

    internal static FileInfo TerminalLogin(string home)
    {
        var gemini = Path.Combine(home, ".gemini");
        var cli = Path.Combine(gemini, "antigravity-cli");
        var login = new FileInfo(Path.Combine(cli, "antigravity-oauth-token-unified"));
        if (new DirectoryInfo(gemini).LinkTarget != null || new DirectoryInfo(cli).LinkTarget != null ||
            login.LinkTarget != null || new FileInfo(login.FullName + "-session").LinkTarget != null)
            throw new IOException("Unexpected agy authentication link.");
        return login;
    }

#if MAC_PERSONAL || WINDOWS_PROJECTS
    internal async Task<string> VerifyTerminalAsync(string id, string home, string email, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireIdle(id);
        if (CheckedHome(id) != home ||
            !OperatingSystem.IsWindows() && TerminalLogin(home) is not { Exists: true, Length: > 0 })
            throw new InvalidDataException();
        var binary = executable ?? AntigravityCliStatus.FindExecutable() ?? throw new FileNotFoundException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            if (!await AntigravityCliStatus.CheckIdentityAsync(binary, home, email, timeout.Token))
                throw new InvalidDataException();
        }
        finally
        {
            timeout.Token.ThrowIfCancellationRequested();
            if (CurrentHome(id) != home) throw new InvalidDataException();
        }
        return binary;
    }
#endif

    // Only the last stage, never CLI output, email, credentials, or an OAuth URL.
    internal Task RecordStageAsync(string id, string stage) => Task.Run(() => RecordStage(id, stage));

    private void RecordStage(string id, string stage)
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

    internal Task ConnectAsync(string id, string email, CancellationToken token, bool onlyIfUnlinked = false) =>
        ConnectCoreAsync(id, email, null, token, onlyIfUnlinked);

    // For account addition the verified CLI identity determines the destination.
    // Never use an email as a path or replace an existing profile before verification.
    internal async Task<(string Id, string Email)> EnrollAsync(
        Func<string, string?> findAccount, CancellationToken token)
    {
        var stagingId = Guid.NewGuid().ToString();
        bool adopted = false;
        try
        {
            var result = await ConnectCoreAsync(stagingId, null, findAccount, token);
            adopted = result.Id == stagingId;
            return result;
        }
        finally { if (!adopted) Remove(stagingId); }
    }

    private async Task<(string Id, string Email)> ConnectCoreAsync(string id, string? expectedEmail,
        Func<string, string?>? findAccount, CancellationToken token, bool onlyIfUnlinked = false)
    {
        var binary = executable ?? AntigravityCliStatus.FindExecutable() ?? throw new FileNotFoundException();
        var directory = AccountDirectory(id);
        // First use must never silently become a relink, even if another connection
        // completes while the user is choosing an account in the browser.
        if (onlyIfUnlinked && ActiveHome(directory) != null)
            throw new InvalidOperationException("Profile already linked.");

#if MAC_PERSONAL || WINDOWS_PROJECTS
        RequireIdle(id);
#endif
        var key = Guid.NewGuid();
        var candidate = Home(directory, key);
        CliPlatform.Current.CreateProfileDirectory(CliTool.Antigravity, candidate);
        RecordStage(id, "checking-empty-profile");
        bool committed = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var ct = timeout.Token;
            if (await AntigravityCliStatus.RunAsync(binary, candidate, ct, AgyCommand.Status) != null)
                throw new InvalidOperationException("New agy profile already signed in.");
            RecordStage(id, "browser-login");
            var email = await SignInAsync(binary, candidate, ct);
            if (expectedEmail != null && !string.Equals(expectedEmail.Trim(), email, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("agy account mismatch.");
            // Reject a Windows CLI that only authenticated via its shared store.
            // The staged generation must own a persisted file before activation.
            if (OperatingSystem.IsWindows() && TerminalLogin(candidate) is not { Exists: true, Length: > 0 })
                throw new UnauthorizedAccessException("Missing isolated agy login.");
            ct.ThrowIfCancellationRequested();
            if (findAccount?.Invoke(email) is { } existingId)
            {
                id = existingId;
                directory = AccountDirectory(id);
                CliPlatform.Current.CreateProfileDirectory(CliTool.Antigravity, directory);
                var destination = Home(directory, key);
                Directory.Move(candidate, destination);
                candidate = destination;
            }
            StorageLocation.RequireActiveStore();
            var previous = ActiveHome(directory);
            if (onlyIfUnlinked && previous != null)
                throw new InvalidOperationException("Profile changed during initial link.");
#if MAC_PERSONAL || WINDOWS_PROJECTS
            RequireIdle(id);
            // A terminal can leave project history in the home. Keep it in place
            // and promote only the verified file login from the staging directory.
            if (previous != null && TerminalSessions.HasMarker(previous))
            {
                var live = TerminalLogin(previous);
                var staged = TerminalLogin(candidate);
                if (!staged.Exists || staged.Length == 0) throw new InvalidDataException();
                ct.ThrowIfCancellationRequested();
                if (live.Exists) TerminalProtection.Exchange(live.FullName, staged.FullName);
                else File.Move(staged.FullName, live.FullName);
                RecordStage(id, "profile-saved");
                return (id, email);
            }
#endif
            RecordStage(id, "identity-verified");
            // A quota request can fail independently of OAuth. Commit the verified home
            // before any quota request so that refresh can retry without another login.
            ct.ThrowIfCancellationRequested();
            var pending = Path.Combine(directory, key.ToString("N") + ".tmp");
            try
            {
                await File.WriteAllTextAsync(pending, key.ToString("N"), ct);
                ct.ThrowIfCancellationRequested();
                StorageLocation.RequireActiveStore();
#if MAC_PERSONAL || WINDOWS_PROJECTS
                RequireIdle(id);
                if (CurrentHome(id) != previous) throw new IOException("agy generation changed during sign-in.");
#endif
                File.Move(pending, Marker(directory), overwrite: !onlyIfUnlinked);
                committed = true;
                RecordStage(id, "profile-saved");
            }
            finally { File.Delete(pending); }
            StorageLocation.RequireActiveStore();
            if (previous != null && Directory.Exists(previous)) Directory.Delete(previous, true);
            return (id, email);
        }
        finally
        {
            if (!committed && Directory.Exists(candidate))
            {
                StorageLocation.RequireActiveStore();
                Directory.Delete(candidate, true);
            }
        }
    }

    private static async Task<string> SignInAsync(string binary, string home, CancellationToken token)
    {
        using var stopLogin = CancellationTokenSource.CreateLinkedTokenSource(token);
        var login = AntigravityCliStatus.RunAsync(binary, home, stopLogin.Token, AgyCommand.Login);
        try
        {
            // Browser sign-in can persist credentials before the interactive CLI exits.
            // Only an independent CLI process in this exact home can confirm persistence.
            while (await Task.WhenAny(login, Task.Delay(3000, token)) != login)
            {
                token.ThrowIfCancellationRequested();
                if (await AntigravityCliStatus.RunAsync(binary, home, token, AgyCommand.Status) != null)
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
            var status = await AntigravityCliStatus.RunAsync(binary, home, token, AgyCommand.Status);
            if (AntigravityCliStatus.SignedInEmail(status) is { } email) return email;
            if (!string.IsNullOrWhiteSpace(status))
                throw new InvalidDataException("agy account mismatch.");
        }
        throw new UnauthorizedAccessException("No persisted agy sign-in.");
    }

    internal async Task<IReadOnlyList<ModelQuotaInfo>> ReadAsync(string id, string email, CancellationToken token)
    {
        var usage = await Task.Run(() => ReadOnWorkerAsync(id, email, token), token).ConfigureAwait(false);
        // Reconnect replaces the whole snapshot. A disabled row alone verifies
        // no balance. Normal refresh can still combine the raw CLI and Google data.
        if (!usage.Quotas.Any(q => q.ModelId == "agy-gemini" && !q.Disabled && AntigravityCliStatus.IsWindowQuota(q)))
            throw new InvalidOperationException("agy usage unavailable.");
        return usage.Quotas;
    }

    // Windows may already be on the worker that checked the profile directory.
    internal async Task<AgyUsageSnapshot> ReadOnWorkerAsync(string id, string email, CancellationToken token,
        AntigravityTiming? timing = null, Func<Task<bool>>? requestCredits = null)
    {
#if MAC_PERSONAL || WINDOWS_PROJECTS
        RequireIdle(id);
#endif
        token.ThrowIfCancellationRequested();
        var home = CheckedHome(id);
        if (home == null || !Directory.Exists(home)) throw new DirectoryNotFoundException();
        var binary = executable ?? AntigravityCliStatus.FindExecutable() ?? throw new FileNotFoundException();
        AgyUsageSnapshot usage;
        try { usage = await AntigravityCliStatus.ReadVerifiedUsageAsync(binary, home, email, token, timing, requestCredits); }
        finally
        {
            // A previous generation's auth failure cannot invalidate its replacement.
            token.ThrowIfCancellationRequested();
            if (ActiveHome(AccountDirectory(id)) != home)
                throw new InvalidOperationException("agy profile changed during refresh.");
        }
        if (!usage.Quotas.Any(q => q.ModelId == "agy-gemini" && AntigravityCliStatus.IsWindowQuota(q)))
            throw new InvalidOperationException("agy usage unavailable.");
        return usage;
    }

    internal void Remove(string id)
    {
        if (!Guid.TryParse(id, out _)) return;
        var directory = AccountDirectory(id);
        StorageLocation.RequireActiveStore();
#if MAC_PERSONAL || WINDOWS_PROJECTS
        RequireIdle(id);
#endif
        try { Directory.Delete(directory, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }
}
