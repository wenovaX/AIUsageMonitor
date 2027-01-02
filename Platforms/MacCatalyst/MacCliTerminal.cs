#if MAC_PERSONAL
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Foundation;

namespace AIUsageMonitor.Services;

// Only a short-lived local endpoint goes through the shell. Credentials never
// leave the selected profile; the executable and directory travel as data.
internal static class MacCliTerminal
{
    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "realpath")]
    private static extern IntPtr RealPath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[] resolved);

    [DllImport("/usr/lib/libproc.dylib", EntryPoint = "proc_pidpath")]
    private static extern int ProcessPath(int pid, byte[] path, uint length);

    private static string Resolve(string path)
    {
        var bytes = new byte[1024]; // Darwin PATH_MAX
        if (RealPath(path, bytes) == IntPtr.Zero) throw new IOException();
        return Encoding.UTF8.GetString(bytes, 0, Array.IndexOf(bytes, (byte)0));
    }

    internal static string Project(string selected, bool managed = false)
    {
        if (!Path.IsPathFullyQualified(selected) || !Directory.Exists(selected))
            throw new CodexCliException("errors.terminal_folder");
        string path = Resolve(selected);
        if (!ProjectFolderPolicy.Allows(path, managed, AgentWorkspace.Root,
            Resolve(AppDataPaths.UserDataDirectory), Resolve(NSBundle.MainBundle.BundlePath),
            Resolve(StorageLocation.DefaultMacParent)))
            throw new CodexCliException("errors.terminal_folder");
        return path;
    }

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static bool IsHelper(Socket socket, string helper)
    {
        Span<byte> pid = stackalloc byte[4];
        // Darwin SOL_LOCAL / LOCAL_PEERPID, in native byte order.
        if (socket.GetRawSocketOption(0, 2, pid) != pid.Length) return false;
        var bytes = new byte[4096];
        var count = ProcessPath(BitConverter.ToInt32(pid), bytes, (uint)bytes.Length);
        return count > 0 && Resolve(Encoding.UTF8.GetString(bytes, 0, count).TrimEnd('\0')) == Resolve(helper);
    }

    internal static async Task<NetworkStream> StartAsync(AiProvider provider, string executable, string home, string[] project, bool managed,
        Func<Task> checkAsync, CancellationToken cancel, TerminalLaunchOptions? options = null)
    {
        bool agy = provider switch
        {
            AiProvider.Codex => false,
            AiProvider.Antigravity => true,
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
        // R resumes one newly created thread in the registered Codex profile.
        // The managed flag describes the project folder, not the credential store.
        string? thread = null;
        string? image = null;
        if (options != null)
        {
            cancel.ThrowIfCancellationRequested();
            StorageLocation.RequireActiveStore();
            if (agy || options is not { Conversation: Guid id, Model: null, CodexEffort: null } ||
                id == Guid.Empty || project.Length != 1 ||
                !Guid.TryParseExact(Path.GetFileName(home), "N", out var profile) || profile == Guid.Empty ||
                home != LocalAppData.CheckedProfileDirectory(profile) ||
                !Path.IsPathFullyQualified(executable) || executable.Any(char.IsControl))
                throw new InvalidDataException();
            TerminalProjects.Resolve(project, folder => Project(folder, managed));
            image = Resolve(executable);
            thread = id.ToString("D");
        }
        FileInfo Login() => agy ? AntigravityProfiles.TerminalLogin(home) : new(Path.Combine(home, "auth.json"));
        var auth = Login();
        if (!auth.Exists || auth.LinkTarget != null || auth.Length == 0)
            throw new CodexCliException(agy ? "errors.agy_terminal_login" : "errors.codex_cli_signed_out");
        var stamp = auth.LastWriteTimeUtc;
        var tmp = new DirectoryInfo(Path.Combine(home, "tmp"));
        if (!tmp.Exists || tmp.LinkTarget != null) throw new IOException();
        // Uppercase tool codes are exclusively for AI Deck's isolated profiles.
        string[] paths = [executable, home, tmp.FullName, project[0], AppDataPaths.UserDataDirectory, .. project.Skip(1), ""];
        var plan = (thread != null ? "R" : agy ? "A" : "C") + (char)(project.Length - 1) + string.Join('\0', paths);
        if (thread != null) plan += thread + '\0';
        return await HandoffAsync(agy, plan, checkAsync, () =>
        {
            auth = Login();
            tmp.Refresh();
            if (image != null && Resolve(executable) != image ||
                !TerminalSessions.IsHomeBusy(home) || !auth.Exists || auth.LinkTarget != null ||
                auth.LastWriteTimeUtc != stamp || !tmp.Exists || tmp.LinkTarget != null ||
                project.Any(folder => Project(folder, managed) != folder)) throw new CodexCliException("errors.terminal_changed");
        }, cancel);
    }

    internal static string ExternalMarker(Guid conversation)
    {
        // Match lock_external in Terminal.c. Keep provider identifiers out of filenames.
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(conversation.ToString("D"))));
        return Path.Combine(AppDataPaths.UserDataDirectory, ".aideck-resume-" + hash);
    }

    internal static bool IsExternalBusy(Guid conversation) =>
        conversation == Guid.Empty || TerminalSessions.IsMarkerBusy(ExternalMarker(conversation));

    internal static async Task<NetworkStream> StartExternalAsync(bool agy, string executable,
        string originalHome, string databaseHome, string folder, Guid conversation, Func<Task> check, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        StorageLocation.RequireActiveStore();
        if (conversation == Guid.Empty || new[] { executable, originalHome, databaseHome, folder }
            .Any(p => !Path.IsPathFullyQualified(p) || p.Any(char.IsControl)))
            throw new InvalidDataException();
        originalHome = Path.TrimEndingDirectorySeparator(originalHome);
        databaseHome = Path.TrimEndingDirectorySeparator(databaseHome);
        string data = AppDataPaths.UserDataDirectory;
        string image = Resolve(executable);
        void Validate()
        {
            if (Resolve(executable) != image || !Directory.Exists(originalHome) || !Directory.Exists(databaseHome) ||
                Resolve(originalHome) != originalHome || Resolve(databaseHome) != databaseHome ||
                Project(folder) != folder || !ProjectFolderPolicy.Outside(databaseHome, data, folder) ||
                (agy ? originalHome != Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) ||
                    databaseHome != Path.Combine(originalHome, ".gemini", "antigravity-cli")
                    : !ProjectFolderPolicy.Outside(originalHome, data, folder)))
                throw new CodexCliException("errors.terminal_changed");
        }
        Validate();
        if (IsExternalBusy(conversation)) throw new TerminalBusyException();
        // A lowercase request carries only one project and one explicit thread ID.
        // Leave the original CLI's keychain and files under the CLI's control.
        string plan = (agy ? "a\0" : "c\0") + string.Join('\0', executable, originalHome,
            databaseHome, folder, data, conversation.ToString("D"), "");
        return await HandoffAsync(agy, plan, check, () =>
        {
            Validate();
            if (!IsExternalBusy(conversation)) throw new CodexCliException("errors.terminal_changed");
        }, token);
    }

    private static async Task<NetworkStream> HandoffAsync(bool agy, string plan, Func<Task> checkAsync,
        Action validateReady, CancellationToken cancel)
    {
        var helper = Path.Combine(NSBundle.MainBundle.BundlePath, "Contents", "Helpers", "AIUsageTerminal");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        var handoff = Directory.CreateTempSubdirectory("aum-");
        try
        {
            var path = Path.Combine(handoff.FullName, "once");
            var file = Path.Combine(handoff.FullName, agy ? "Antigravity.command" : "Codex.command");
            using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            server.Bind(new UnixDomainSocketEndPoint(path));
            server.Listen(1);
            await File.WriteAllTextAsync(file, $"#!/bin/sh\nexec {Quote(helper)} {Quote(path)}\n", token);
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var open = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            // Opening a command creates a fresh TTY. Forcing a second Terminal.app
            // instance can also restore unrelated windows from the first one.
            open.ArgumentList.Add("-b");
            open.ArgumentList.Add("com.apple.Terminal");
            open.ArgumentList.Add(file);
            using var process = Process.Start(open) ?? throw new IOException();
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0) throw new IOException();
            var peer = await server.AcceptAsync(token);
            var stream = new NetworkStream(peer, ownsSocket: true);
            try
            {
                if (!IsHelper(peer, helper)) throw new IOException();
                await checkAsync();
                await stream.WriteAsync(Encoding.UTF8.GetBytes(plan), token);
                var response = new byte[1];
                await stream.ReadExactlyAsync(response, token);
                if (response[0] != 'R') throw new IOException();
                await checkAsync();
                StorageLocation.RequireActiveStore();
                validateReady();
                token.ThrowIfCancellationRequested();
                await stream.WriteAsync(new byte[] { (byte)'G' }, token);
                await stream.ReadExactlyAsync(response, token);
                if (response[0] != 'S') throw new IOException();
                return stream;
            }
            catch { stream.Dispose(); throw; }
        }
        finally
        {
            try { handoff.Delete(recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Log.Error("Terminal request cleanup failed."); }
        }
    }
}
#endif
