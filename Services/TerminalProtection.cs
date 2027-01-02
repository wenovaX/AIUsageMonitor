using System.Runtime.InteropServices;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

// A failed restore can leave the only original credentials in the staged home.
internal sealed class CodexLoginRecoveryException : CodexCliException
{
    internal CodexLoginRecoveryException() : base("errors.codex_cli_recovery") { }
}

#if MAC_PERSONAL || WINDOWS_PROJECTS
// An active terminal is a temporary reservation, not an authentication failure.
internal sealed class TerminalBusyException : OperationCanceledException
{
    internal const string MessageKey = "errors.terminal_busy";
}
#endif

internal static class TerminalProtection
{
#if MAC_PERSONAL || WINDOWS_PROJECTS
    // Capture on the dispatcher. File and lock probes only see value identifiers.
    internal readonly record struct Profile(Guid? Codex, string? Agy, Guid? Gemini = null, Guid? OpenAi = null)
    {
        internal static Profile Capture(IRefreshableAccount? account) => account switch
        {
            CodexAccount row => new(row.CliProfileId, null),
            CloudAccount row => new(null, row.id),
#if WINDOWS_PROJECTS
            // Match cleanup even if the fingerprint is too damaged to authorize a launch.
            ApiProjectAccount api when api.TerminalOwner is { } owner =>
                owner.Provider == AiProvider.OpenAiApi ? new(null, null, OpenAi: owner.AccountId)
                    : new(null, null, owner.AccountId),
#endif
            _ => default
        };

        internal bool IsBusy() =>
#if WINDOWS_PROJECTS
            Gemini is Guid project ? TerminalSessions.IsHomeBusy(GeminiTerminal.Home(project)) :
            OpenAi is Guid api ? TerminalSessions.IsHomeBusy(OpenAiTerminal.Home(api)) :
#endif
            Codex is Guid id ? TerminalSessions.IsBusy(id)
            : Agy != null && AntigravityProfiles.Current.IsBusy(Agy);

        internal bool HasHistory() =>
#if WINDOWS_PROJECTS
            Gemini is Guid project ? Directory.Exists(GeminiTerminal.Home(project)) :
            OpenAi is Guid api ? Directory.Exists(OpenAiTerminal.Home(api)) :
#endif
            Codex is Guid id ? TerminalSessions.HasHistory(id)
            : Agy != null && AntigravityProfiles.Current.HasHistory(Agy);
    }

    internal static Task RequireIdleAsync(Guid? profile) =>
        profile == null ? Task.CompletedTask : Task.Run(() => RequireIdle(profile));

    internal static void RequireIdle(Guid? profile)
    {
        if (profile is Guid id && TerminalSessions.IsBusy(id))
            throw new TerminalBusyException();
    }
#endif

    // Exists also returns false on access errors. Recover only a genuinely absent file.
    internal static bool LoginMissing(Guid home)
    {
        StorageLocation.RequireActiveStore();
        var file = AuthFile(home);
        try { _ = File.GetAttributes(file.FullName); }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        return false;
    }

    internal static void RequireMissingLogin(Guid home)
    {
#if MAC_PERSONAL || WINDOWS_PROJECTS
        RequireIdle(home);
#endif
        if (!LoginMissing(home)) throw new CodexCliAuthenticationException("errors.codex_cli_unverified");
    }

    // Sessions and SQLite indices can refer to absolute paths inside CODEX_HOME.
    // Keep the verified account's home in place. The staging login already verified
    // the identity. Swap only its credentials and restore them on failed persistence.
    internal static async Task ReauthenticateAsync(Guid home, Guid candidate, Func<Task> save,
        string? expectedEmail = null)
    {
        if (home == candidate) throw new InvalidOperationException();
        var (live, staged, hadLogin) = await Task.Run(() =>
        {
#if MAC_PERSONAL || WINDOWS_PROJECTS
            RequireIdle(home);
#endif
            StorageLocation.RequireActiveStore();
            var current = AuthFile(home);
            var incoming = AuthFile(candidate);
            if (expectedEmail != null)
            {
                var prior = ExternalLogin.TryCodexProfile(home, expectedEmail);
                var next = ExternalLogin.TryCodexProfile(candidate, expectedEmail);
                if (prior == null || next == null || !current.Exists)
                    throw new CodexCliAuthenticationException("errors.codex_cli_unverified");
                if (prior != next)
                    throw new CodexCliAuthenticationException("errors.codex_cli_wrong_account");
            }
            if (!incoming.Exists || incoming.Length == 0) throw new InvalidDataException();
            bool exists = current.Exists;
            if (exists) Exchange(current.FullName, incoming.FullName);
            else File.Move(incoming.FullName, current.FullName);
            return (current.FullName, incoming.FullName, exists);
        });
        try { await save(); }
        catch
        {
            try
            {
                await Task.Run(() =>
                {
                    StorageLocation.RequireActiveStore();
                    if (hadLogin) Exchange(live, staged);
                    else File.Move(live, staged);
                });
            }
            catch { throw new CodexLoginRecoveryException(); }
            throw;
        }
        // Caller discards the staging profile only after the login has committed.
    }

    private static FileInfo AuthFile(Guid id)
    {
        var file = new FileInfo(Path.Combine(LocalAppData.CheckedProfileDirectory(id), "auth.json"));
        if (file.LinkTarget != null || Directory.Exists(file.FullName) ||
            (file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            throw new IOException("Unexpected Codex authentication path.");
        return file;
    }

    internal static void Exchange(string first, string second)
    {
#if !MACCATALYST && !MAC_PERSONAL
        // Keep the original in the staging directory until persistence succeeds.
        // File.Replace is atomic on the volume shared by both profile generations.
        var backup = second + "." + Guid.NewGuid().ToString("N") + ".swap";
        try { File.Replace(second, first, backup); }
        catch when (File.Exists(backup)) { throw new CodexLoginRecoveryException(); }
        try { File.Move(backup, second); }
        catch
        {
            try { File.Replace(backup, first, null); }
            catch { throw new CodexLoginRecoveryException(); }
            throw;
        }
#else
        const uint RenameSwap = 2;
        if (Rename(first, second, RenameSwap) != 0)
            throw new IOException("Unable to exchange CLI authentication files.");
#endif
    }

#if MACCATALYST || MAC_PERSONAL
    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "renamex_np")]
    private static extern int Rename([MarshalAs(UnmanagedType.LPUTF8Str)] string first,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string second, uint flags);
#endif
}
