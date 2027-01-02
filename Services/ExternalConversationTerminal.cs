#if WINDOWS_PROJECTS || MAC_PERSONAL
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.PlatformImplementations;
#if MAC_PERSONAL
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
#endif

namespace AIUsageMonitor.Services;

// Deliberately separate from CliProcess.Terminal: an imported folder never
// authorizes an AI Deck profile to adopt another profile's credentials or data.
internal class ExternalConversationTerminal
{
    internal virtual WorkspaceDiscovery Discover() => WorkspaceDiscovery.ForUser();

    internal virtual string? FindExecutable(CliTool tool) => CliPlatform.Current.FindExecutable(tool);

    internal virtual IDisposable? LockImage(WorkspaceIndexKind kind, string executable)
    {
#if WINDOWS_PROJECTS
        return kind == WorkspaceIndexKind.Codex ? WindowsCliPlatform.LockTrustedCodex(executable)
            : WindowsCliPlatform.LockTrustedAgy(executable);
#else
        return null; // MacCliTerminal validates the resolved image through the TTY handshake.
#endif
    }

    private static ProcessStartInfo Original(WorkspaceIndexLocation index, string executable)
    {
        bool agy = index.Kind == WorkspaceIndexKind.AntigravityCli;
        if (!agy && index.Kind != WorkspaceIndexKind.Codex) throw new InvalidDataException();
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        CliPlatform.Current.ConfigureProcess(agy ? CliTool.Antigravity : CliTool.Codex, start, null);
        foreach (string key in new[]
        {
            "AGY_HOME", "AGY_CLI_HOME", "AGY_CLI_FORCE_FILE_TOKEN_STORAGE", "GEMINI_CLI_HOME",
            "GEMINI_API_KEY", "GOOGLE_API_KEY", "AGY_ADC_AUTH", "GOOGLE_APPLICATION_CREDENTIALS",
            "CLOUDSDK_AUTH_ACCESS_TOKEN", "GOOGLE_OAUTH_ACCESS_TOKEN", "GOOGLE_GEMINI_BASE_URL",
            "OPENAI_API_KEY", "CODEX_API_KEY", "AIDECK_OPENAI_API_KEY", "CODEX_ACCESS_TOKEN",
            "OPENAI_BASE_URL", "OPENAI_API_BASE", "CODEX_HOME", "CODEX_SQLITE_HOME", "CODEX_THREAD_ID",
            "CODEX_SHELL", "CODEX_INTERNAL_ORIGINATOR_OVERRIDE", "CODEX_REMOTE", "CODEX_REMOTE_TOKEN",
            "CODEX_AUTH_TOKEN", "NODE_OPTIONS", "GOOGLE_CLOUD_PROJECT", "GOOGLE_CLOUD_QUOTA_PROJECT", "CLOUDSDK_CONFIG"
        }) start.Environment.Remove(key);
        if (agy)
        {
            start.Environment["HOME"] = index.Home;
            start.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        }
        else
        {
            start.Environment["CODEX_HOME"] = index.Home;
            start.Environment["CODEX_SQLITE_HOME"] = index.DatabaseHome;
        }
        return start;
    }

    internal static async Task<ExternalState> ReadAgyAsync(WorkspaceIndexLocation index, string executable,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        async Task<string> Run(params string[] arguments)
        {
            var start = Original(index, executable);
            start.WorkingDirectory = index.Home;
            start.CreateNoWindow = start.RedirectStandardInput = start.RedirectStandardError =
                start.RedirectStandardOutput = true;
            start.Environment["NO_COLOR"] = "1";
            foreach (var arg in arguments) start.ArgumentList.Add(arg);
            return await AntigravityCliStatus.RunProcessAsync(start, timeout.Token).ConfigureAwait(false)
                ?? throw new InvalidDataException();
        }
        async Task<string> Login() => AntigravityCliStatus.SignedInEmail(await Run("login", "--status"))
            ?.ToUpperInvariant() ?? throw new InvalidDataException();
        var email = await Login().ConfigureAwait(false);
        var list = await Run("conversations", "list", "--limit", "0");
        if (await Login().ConfigureAwait(false) != email) throw new InvalidDataException();
        var visible = new Dictionary<Guid, bool>();
        foreach (var (id, idle) in AgyConversationStatus.Entries(list))
            if (!visible.TryAdd(id, idle)) visible[id] = false;
        return new(new(email, null), visible);
    }

#if WINDOWS_PROJECTS
    private static string Marker(Guid id) => Path.Combine(AppDataPaths.UserDataDirectory,
        ".aideck-resume-" + Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(id.ToString("D")))));

    internal static bool IsBusy(Guid id) => id == Guid.Empty || File.Exists(Marker(id));

    // The inherited handle removes the marker when the last console exits.
    // It lives in AI Deck storage, never beside an external conversation.
    internal static Microsoft.Win32.SafeHandles.SafeFileHandle Reserve(Guid id)
    {
        if (id == Guid.Empty || new DirectoryInfo(AppDataPaths.UserDataDirectory).LinkTarget != null)
            throw new InvalidDataException();
        try
        {
            return File.OpenHandle(Marker(id), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                FileOptions.DeleteOnClose);
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 80 or 183) { throw new TerminalBusyException(); }
    }

    internal static ProcessStartInfo Command(WorkspaceIndexLocation index, string executable,
        string folder, Guid conversation)
    {
        if (conversation == Guid.Empty || !Path.IsPathFullyQualified(executable) ||
            !Path.IsPathFullyQualified(folder)) throw new InvalidDataException();
        var start = Original(index, executable);
        start.WorkingDirectory = folder;
        bool agy = index.Kind == WorkspaceIndexKind.AntigravityCli;
        start.ArgumentList.Add(agy ? "--no-server" : "--no-daemon");
        if (!agy)
        {
            // Use the same credential store that passed the current-account check.
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("cli_auth_credentials_store=file");
        }
        start.ArgumentList.Add(agy ? "--conversation" : "resume");
        start.ArgumentList.Add(conversation.ToString("D"));
        return start;
    }
#else
    internal static bool IsBusy(Guid id) => MacCliTerminal.IsExternalBusy(id);

    // A context transfer reads the source without launching an external CLI.
    // Coordinate with Terminal.c's lock_external for exactly that operation.
    internal static IDisposable Reserve(Guid id)
    {
        if (id == Guid.Empty) throw new InvalidDataException();
        StorageLocation.RequireActiveStore();
        var path = MacCliTerminal.ExternalMarker(id);
        var name = Path.GetFileName(path);
        var tree = StorageTransfer.OpenDirectory(AppDataPaths.UserDataDirectory);
        SafeFileHandle? marker = null;
        try
        {
            if (Flock(tree, 1 | 4 /* LOCK_SH | LOCK_NB */) != 0) throw new TerminalBusyException();
            StorageLocation.RequireActiveStore();
            marker = OpenMarker(tree, name, ReadMarker);
            if (marker.IsInvalid && Marshal.GetLastPInvokeError() == 2 /* ENOENT */)
            {
                marker.Dispose();
                // Exclusive creation never opens an existing link or overwrites a file.
                try
                {
                    using var created = new FileStream(path, new FileStreamOptions
                    {
                        Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                        UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                    });
                }
                catch (IOException) when (File.Exists(path)) { throw new TerminalBusyException(); }
                marker = OpenMarker(tree, name, ReadMarker);
            }
            if (marker.IsInvalid) throw new InvalidDataException();
            if (Flock(marker, 2 | 4 /* LOCK_EX | LOCK_NB */) != 0) throw new TerminalBusyException();
            StorageLocation.RequireActiveStore();
            var lease = new SourceLease(tree, marker, name);
            if (!lease.OwnsMarker()) throw new InvalidDataException();
            return lease;
        }
        catch
        {
            marker?.Dispose();
            tree.Dispose();
            throw;
        }
    }

    private sealed class SourceLease(SafeFileHandle tree, SafeFileHandle marker, string name) : IDisposable
    {
        private int _closed;

        internal bool OwnsMarker()
        {
            using var current = OpenMarker(tree, name, ReadMarker);
            return !current.IsInvalid &&
                StorageTransfer.InspectPrivateMarker(current) == StorageTransfer.InspectPrivateMarker(marker);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            using (tree)
            using (marker)
            {
                // Unlink only our inode while still locked. If unavailable, an
                // unlocked marker can safely be reused on the next attempt.
                try
                {
                    if (OwnsMarker()) UnlinkMarker(tree, name, 0);
                }
                catch (IOException) { }
            }
        }
    }

    private const int ReadMarker = 0x01000104; // Darwin O_CLOEXEC | O_NOFOLLOW | O_NONBLOCK | O_RDONLY
    private const string SystemLibrary = "/usr/lib/libSystem.B.dylib";
    [DllImport(SystemLibrary, EntryPoint = "openat", SetLastError = true)]
    private static extern SafeFileHandle OpenMarker(SafeFileHandle directory,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);
    [DllImport(SystemLibrary, EntryPoint = "flock")]
    private static extern int Flock(SafeFileHandle handle, int operation);
    [DllImport(SystemLibrary, EntryPoint = "unlinkat")]
    private static extern int UnlinkMarker(SafeFileHandle directory,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);
#endif

    internal async Task<TerminalRun> StartAsync(WorkspaceIndexLocation index, string executable,
        string folder, Guid conversation, Func<Task> check, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ExternalConversationSession.AllowedIndex(index) || DesktopTerminal.Project(folder) != folder ||
            conversation == Guid.Empty) throw new InvalidDataException();
#if WINDOWS_PROJECTS
        using var image = LockImage(index.Kind, executable);
        using var lease = Reserve(conversation);
        var start = Command(index, executable, folder, conversation);
        await check().ConfigureAwait(false);
        if (DesktopTerminal.Project(folder) != folder) throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        return new(WindowsConsole.Start(start, lease));
#else
        var run = await MacCliTerminal.StartExternalAsync(index.Kind == WorkspaceIndexKind.AntigravityCli,
            executable, index.Home, index.DatabaseHome, folder, conversation, check, token);
        return new(DesktopTerminal.WaitAsync(run));
#endif
    }
}
#endif
