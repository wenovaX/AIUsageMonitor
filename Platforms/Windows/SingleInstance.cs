using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace AIUsageMonitor.Services;

// One owner per portable data directory. An early second launch leaves a signal
// pending until the first window has a handler, without opening a second store.
internal static class SingleInstance
{
    private static EventWaitHandle? _activation;
    private static RegisteredWaitHandle? _listener;

    internal static bool TryStart(string dataDirectory)
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory)).ToUpperInvariant())));
        // Keep the signal name stable so the previous EXE cannot open the same store twice.
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, "AIUsageMonitor." + key,
            new NamedWaitHandleOptions { CurrentSessionOnly = true, CurrentUserOnly = true }, out bool first);
        if (first)
        {
            _activation = signal;
            return true;
        }

        using (signal)
        {
            // Only the user-launched process can pass foreground permission to the first window.
            using var current = Process.GetCurrentProcess();
            if (Environment.ProcessPath is { } executable)
            {
                GrantForeground(current, executable);
                // An in-place upgrade may leave the original portable app running.
                if (Path.GetFileName(executable).Equals(AppBrand.FileStem + ".exe", StringComparison.OrdinalIgnoreCase))
                    GrantForeground(current, Path.Combine(Path.GetDirectoryName(executable)!, "AIUsageMonitor.exe"));
            }
            signal.Set();
        }
        return false;
    }

    private static void GrantForeground(Process current, string executable)
    {
        foreach (var other in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
        {
            using (other)
            {
                try
                {
                    if (other.Id != current.Id && other.SessionId == current.SessionId &&
                        string.Equals(other.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase))
                        AllowSetForegroundWindow(other.Id);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Exited or inaccessible process. The activation event still works.
                }
            }
        }
    }

    internal static void Listen(Action show)
    {
        _listener ??= ThreadPool.RegisterWaitForSingleObject(_activation!,
            static (callback, _) => UiCallback.Run(UiOperation.Activation, (Action)callback!),
            show, Timeout.Infinite, executeOnlyOnce: false);
    }

#if DOCUMENTATION_PREVIEW
    // Launch the isolated preview again. A broken gate must not leave a second preview running.
    internal static async Task CheckActivationAsync(Microsoft.UI.Xaml.Window window, Action<bool> checkVisibility)
    {
        var app = window.AppWindow;
        var presenter = (Microsoft.UI.Windowing.OverlappedPresenter)app.Presenter;
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        foreach (string state in new[] { "visible", "minimized", "hidden" })
        {
            if (state == "minimized") presenter.Minimize();
            if (state == "hidden") app.Hide();
            await Task.Delay(350);
            if (state == "minimized" && presenter.State != Microsoft.UI.Windowing.OverlappedPresenterState.Minimized ||
                state == "hidden" && app.IsVisible)
                throw new InvalidOperationException($"Preview failed to enter {state}.");
            checkVisibility(state != "visible");
            using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false })!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            try { await child.WaitForExitAsync(timeout.Token); }
            finally { if (!child.HasExited) child.Kill(); }
            await Task.Delay(450);
            bool foreground = GetForegroundWindow() == handle;
            await File.AppendAllTextAsync(Path.Combine(AppDataPaths.UserDataDirectory, "activation.txt"),
                $"{state} exit={child.ExitCode} visible={app.IsVisible} state={presenter.State} foreground={foreground}\n");
            if (child.ExitCode != 0 || !app.IsVisible ||
                presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                throw new InvalidOperationException($"Failed to restore {state} preview.");
            checkVisibility(false);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
#endif

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
