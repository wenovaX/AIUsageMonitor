using System.Diagnostics;
using System.Globalization;

namespace AIUsageMonitor.Services;

internal enum SessionEvent
{
    Started, WindowReady, RefreshManual, RefreshScheduled, RefreshFinished,
    NetworkWatcherUnavailable, NetworkOffline, NetworkRestored, RefreshPartial, RefreshDeferred, RefreshFailed,
    RefreshAuthFailed, RefreshTimeout, RefreshTransportFailed, RefreshSlow,
    TrayExit, WindowExit, SystemSessionEnding, WindowDestroyed, ProcessExit,
    CloseFailed, ShutdownFailed, WinUiUnhandled, RuntimeUnhandled, StartupFailed
}

// No free-form fields. In particular, never serialize exception text, paths,
// command lines, account identifiers, provider responses or stack trace strings.
internal static class SessionLog
{
    private static readonly object Gate = new();
    private static StreamWriter? _writer;
    private static string? _path;
    private static bool _fault;
    private const int MaxRoutineBytes = 256 * 1024;

    internal static void Start(string root)
    {
        lock (Gate)
        {
            if (_writer != null) return;
            try
            {
                string folder = Path.Combine(root, "diagnostics");
                Directory.CreateDirectory(folder);
                Rotate(folder);
                string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
                _path = Path.Combine(folder, $"run-{stamp}.active.log");
                _writer = new StreamWriter(new FileStream(_path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                    { AutoFlush = true };
                AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                    Record(SessionEvent.RuntimeUnhandled, e.ExceptionObject as Exception);
                AppDomain.CurrentDomain.ProcessExit += (_, _) => Finish();
                Record(SessionEvent.Started);
            }
            catch { /* Diagnostics must never prevent startup. */ }
        }
    }

    private static void Rotate(string folder)
    {
        // Active processes deny renames. An abandoned file proves only that
        // finalization was not observed, not that the application crashed.
        foreach (string file in Directory.EnumerateFiles(folder, "run-*.active.log").Where(IsSessionFile))
        {
            try { File.Move(file, FinalPath(file, "unknown")); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        foreach (string file in Directory.EnumerateFiles(folder, "run-*.log")
            .Where(file => IsSessionFile(file) && !file.EndsWith(".active.log", StringComparison.Ordinal))
            .OrderDescending(StringComparer.Ordinal).Skip(9))
        {
            try { File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static bool IsSessionFile(string path)
    {
        var parts = Path.GetFileName(path).Split('.');
        return parts.Length == 3 && parts[1] is "active" or "exit" or "fault" or "unknown" &&
            DateTime.TryParseExact(parts[0], "'run-'yyyyMMdd-HHmmss-fffffff",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    }

    private static string FinalPath(string path, string state) => path[..^".active.log".Length] + $".{state}.log";

    internal static void Record(SessionEvent kind, Exception? error = null,
        AiProvider? provider = null, long elapsedMs = 0, int total = 0, int completed = 0)
    {
        lock (Gate)
        {
            try
            {
                if (_writer == null) return;
                if (kind is SessionEvent.WinUiUnhandled or SessionEvent.RuntimeUnhandled or SessionEvent.StartupFailed)
                    _fault = true;
                if (kind is >= SessionEvent.RefreshManual and <= SessionEvent.RefreshSlow &&
                    _writer.BaseStream.Position >= MaxRoutineBytes) return;

                string extra = kind switch
                {
                    SessionEvent.Started => $" build={typeof(SessionLog).Module.ModuleVersionId:N}",
                    SessionEvent.ProcessExit => $" code={Environment.ExitCode}",
                    _ => ""
                };
                if (provider.HasValue) extra += $" provider={provider} ms={elapsedMs}";
                if (total > 0) extra += $" completed={completed}/{total}";
                if (error != null)
                    extra += $" hr={error.HResult:X8}" + AppFrames(error);
                _writer.WriteLine(FormattableString.Invariant($"{DateTime.UtcNow:O} {kind}{extra}"));
            }
            catch { /* A failed diagnostic write must not mask the original failure. */ }
        }
    }

    private static string AppFrames(Exception error)
    {
        try
        {
            string result = "";
            int count = 0;
            foreach (var frame in new StackTrace(error, false).GetFrames())
            {
                var method = frame.GetMethod();
                if (method?.Module != typeof(SessionLog).Module) continue;
                result += $" {method.MetadataToken:X8}+{frame.GetILOffset():X}";
                if (++count == 5) break;
            }
            return result;
        }
        catch { return ""; }
    }

    private static void Finish()
    {
        lock (Gate)
        {
            if (_writer == null) return;
            try
            {
                Record(SessionEvent.ProcessExit);
                _writer.Dispose();
                File.Move(_path!, FinalPath(_path!, _fault ? "fault" : "exit"));
            }
            catch { }
            finally { _writer = null; }
        }
    }
}
