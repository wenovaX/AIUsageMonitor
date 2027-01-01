#if WINDOWS_PROJECTS
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AIUsageMonitor.Services;

// The CLI runs directly in its own console. Its inherited sharing lock outlives
// the monitor. A marker without a live handle records history, never a PID.
internal static class WindowsCliTerminal
{
    internal static bool IsBusy(string home)
    {
        try
        {
            var marker = Marker(home);
            using var probe = File.OpenHandle(marker, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return true; }
    }

    private static string Marker(string home)
    {
        var marker = new FileInfo(Path.Combine(home, TerminalSessions.Marker));
        if (marker.LinkTarget != null) throw new IOException("Invalid terminal marker.");
        return marker.FullName;
    }

    internal static SafeFileHandle Reserve(string home)
    {
        try { return File.OpenHandle(Marker(home), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) { throw new TerminalBusyException(); }
    }

    // The final path expands short names and follows junctions. Reject aliases
    // rather than granting access to a different directory than the user chose.
    internal static bool IsDirectDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path)) return false;
        using var directory = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open,
            0x02000000 /* FILE_FLAG_BACKUP_SEMANTICS */, 0);
        if (directory.IsInvalid) return false;
        var buffer = new StringBuilder(512);
        uint length = GetFinalPathNameByHandleW(directory, buffer, (uint)buffer.Capacity, 0);
        if (length >= buffer.Capacity && length <= 32768)
        {
            buffer.EnsureCapacity((int)length);
            length = GetFinalPathNameByHandleW(directory, buffer, (uint)buffer.Capacity, 0);
        }
        if (length == 0 || length >= buffer.Capacity) return false;
        string actual = buffer.ToString();
        if (actual.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) actual = @"\\" + actual[8..];
        else if (actual.StartsWith(@"\\?\", StringComparison.Ordinal)) actual = actual[4..];
        return actual.Equals(Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase);
    }

    internal static string Project(string selected, bool managed = false)
    {
        if (!IsDirectDirectory(selected) || !ProjectFolderPolicy.Allows(selected, managed, AgentWorkspace.Root,
            AppDataPaths.UserDataDirectory, AppContext.BaseDirectory))
            throw new CodexCliException("errors.terminal_folder");
        return selected;
    }

    private static (long Length, DateTime Modified) Login(AiProvider provider, string home)
    {
        if (!IsDirectDirectory(home) || !Guid.TryParseExact(Path.GetFileName(home), "N", out var id) || id == Guid.Empty)
            throw new CodexCliException("errors.terminal_changed");
        var agy = provider == AiProvider.Antigravity;
        string? expected;
        if (agy)
        {
            var account = Path.GetFileName(Path.GetDirectoryName(home));
            if (!Guid.TryParseExact(account, "N", out _)) throw new CodexCliException("errors.terminal_changed");
            expected = AntigravityProfiles.Current.CurrentHome(account);
        }
        else expected = LocalAppData.CheckedProfileDirectory(id);
        if (!home.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new CodexCliException("errors.terminal_changed");
        var auth = agy ? AntigravityProfiles.TerminalLogin(home) : new FileInfo(Path.Combine(home, "auth.json"));
        if (!auth.Exists || auth.LinkTarget != null || auth.Length == 0)
            throw new CodexCliException(agy ? "errors.agy_terminal_login" : "errors.codex_cli_signed_out");
        return (auth.Length, auth.LastWriteTimeUtc);
    }

    internal static async Task<TerminalRun> StartAsync(AiProvider provider, string executable, string home,
        string[] project, bool managed, Func<Task> check, CancellationToken token, TerminalLaunchOptions? options = null)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(executable) || !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(executable)) throw new CodexCliException("errors.terminal_launch");
        var stamp = Login(provider, home);
        using var lease = Reserve(home);
        await check();
        token.ThrowIfCancellationRequested();
        if (stamp != Login(provider, home)) throw new CodexCliException("errors.terminal_changed");
        TerminalProjects.Resolve(project, folder => Project(folder, managed));
        var start = CliProcess.Terminal(provider, executable, home, project, options);
        token.ThrowIfCancellationRequested();
        return new TerminalRun(WindowsConsole.Start(start, lease));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);
}

// ProcessStartInfo has no CREATE_NEW_CONSOLE or handle allowlist option.
// Pass only the duplicated profile lease and a private environment block.
internal static class WindowsConsole
{
    private const uint NewConsole = 0x10, UnicodeEnvironment = 0x400, ExtendedStartupInfo = 0x80000;
    private const nuint HandleList = 0x20002;

    internal static Task<bool> Start(ProcessStartInfo start, SafeFileHandle lease)
    {
        // No shell. Quotes are invalid in Windows paths. Double trailing backslashes
        // before the closing quote so drive roots and extra folders survive argv parsing.
        static string Quote(string value)
        {
            if (value.Contains('"') || value.Contains('\0')) throw new InvalidDataException();
            return '"' + value + new string('\\', value.Length - value.TrimEnd('\\').Length) + '"';
        }
        var command = new StringBuilder(Quote(start.FileName));
        foreach (var argument in start.ArgumentList) command.Append(' ').Append(Quote(argument));
        var environment = string.Join('\0', start.Environment.Where(p => p.Value != null)
            .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => p.Key + "=" + p.Value)) + "\0\0";
        var startup = new StartupInfo { Size = (uint)Marshal.SizeOf<StartupInfo>() };
#if TERMINAL_TEST
        startup.Flags = 1; // STARTF_USESHOWWINDOW, SW_HIDE for the synthetic client only.
#endif
        nuint size = 0;
        InitializeProcThreadAttributeList(0, 1, 0, ref size);
        if (size == 0) throw new Win32Exception();
        startup.Attributes = Marshal.AllocHGlobal(checked((int)size));
        bool initialized = false;
        try
        {
            initialized = InitializeProcThreadAttributeList(startup.Attributes, 1, 0, ref size);
            if (!initialized) throw new Win32Exception();
            nint current = GetCurrentProcess();
            if (!DuplicateHandle(current, lease, current, out var inherited, 0, true, 2 /* DUPLICATE_SAME_ACCESS */))
                throw new Win32Exception();
            using (inherited)
            {
                var handle = inherited.DangerousGetHandle();
                if (!UpdateProcThreadAttribute(startup.Attributes, 0, HandleList, ref handle, (nuint)nint.Size, 0, 0) ||
                    !CreateProcessW(start.FileName, command, 0, 0, true, NewConsole | UnicodeEnvironment | ExtendedStartupInfo,
                        environment, start.WorkingDirectory, ref startup, out var child))
                    throw new Win32Exception();
                using var thread = new SafeWaitHandle(child.Thread, ownsHandle: true);
                return FailedAsync(new ProcessWait(child.Process));
            }
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(startup.Attributes);
            Marshal.FreeHGlobal(startup.Attributes);
        }
    }

    private sealed class ProcessWait : WaitHandle
    {
        internal ProcessWait(nint process) => SafeWaitHandle = new(process, ownsHandle: true);
    }

    private static async Task<bool> FailedAsync(ProcessWait process)
    {
        using (process)
        {
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var registration = ThreadPool.RegisterWaitForSingleObject(process, (_, _) => exited.TrySetResult(),
                null, Timeout.Infinite, executeOnlyOnce: true);
            try
            {
                await exited.Task.ConfigureAwait(false);
                // CLI Ctrl+C and console close are user-initiated.
                return !GetExitCodeProcess(process.SafeWaitHandle, out uint code) || code is not (0 or 130 or 0xc000013a);
            }
            finally { registration.Unregister(null); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        internal uint Size;
        internal nint Reserved, Desktop, Title;
        internal uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        internal ushort Show, ReservedCount;
        internal nint ReservedBytes, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        internal nint Process, Thread;
        internal uint ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, ref nint value,
        nuint size, nint previous, nint returnSize);
    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(nint source, SafeFileHandle handle, nint target, out SafeFileHandle duplicate,
        uint access, bool inherit, uint options);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool CreateProcessW(string file, StringBuilder command, nint processAttributes,
        nint threadAttributes, bool inherit, uint flags, string environment, string directory,
        ref StartupInfo startup, out ProcessInfo child);
    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(SafeWaitHandle process, out uint code);
}
#endif
