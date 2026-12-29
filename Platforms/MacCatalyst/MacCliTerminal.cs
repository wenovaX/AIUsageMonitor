#if MAC_PERSONAL
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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
        Func<Task> checkAsync, CancellationToken cancel)
    {
        var helper = Path.Combine(NSBundle.MainBundle.BundlePath, "Contents", "Helpers", "AIUsageTerminal");
        bool agy = provider switch
        {
            AiProvider.Codex => false,
            AiProvider.Antigravity => true,
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
        FileInfo Login() => agy ? AntigravityProfiles.TerminalLogin(home) : new(Path.Combine(home, "auth.json"));
        var auth = Login();
        if (!auth.Exists || auth.LinkTarget != null || auth.Length == 0)
            throw new CodexCliException(agy ? "errors.agy_terminal_login" : "errors.codex_cli_signed_out");
        var stamp = auth.LastWriteTimeUtc;
        var tmp = new DirectoryInfo(Path.Combine(home, "tmp"));
        if (!tmp.Exists || tmp.LinkTarget != null) throw new IOException();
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
                // Tool byte, extra folder count byte, then NUL-terminated absolute paths.
                string[] paths = [executable, home, tmp.FullName, project[0], AppDataPaths.UserDataDirectory, .. project.Skip(1), ""];
                var plan = (agy ? "A" : "C") + (char)(project.Length - 1) + string.Join('\0', paths);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(plan), token);
                var response = new byte[1];
                await stream.ReadExactlyAsync(response, token);
                await checkAsync();
                auth = Login();
                tmp.Refresh();
                StorageLocation.RequireActiveStore();
                if (response[0] != 'R' || !TerminalSessions.IsHomeBusy(home) ||
                    !auth.Exists || auth.LinkTarget != null || auth.LastWriteTimeUtc != stamp ||
                    !tmp.Exists || tmp.LinkTarget != null ||
                    project.Any(folder => Project(folder, managed) != folder)) throw new CodexCliException("errors.terminal_changed");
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
