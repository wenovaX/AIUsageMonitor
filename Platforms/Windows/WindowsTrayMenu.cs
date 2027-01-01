using System.Windows.Input;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.UI.Dispatching;

namespace AIUsageMonitor.PlatformImplementations;

// The MAUI adapter's built-in flyout is static. Subscribe to the icon's actual
// message window so a menu opens with current data even while the app is hidden.
internal sealed class WindowsTrayMenu(Action<ICollection<PopupItem>> populate)
{
    internal TaskbarIcon Icon { get; } = new() { ToolTipText = AppBrand.Name, NoLeftClickDelay = true };
    private DispatcherQueue? _dispatcher;
    private ICommand? _show, _exit;
    private int _pending;

    internal void Attach(ICommand show, ICommand exit)
    {
        _show = show;
        _exit = exit;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        Icon.TrayIcon.MessageWindow.MouseEventReceived += OnMouse;
        Icon.TrayIcon.MessageWindow.KeyboardEventReceived += OnKeyboard;
    }

    internal void Detach()
    {
        _dispatcher = null;
        Icon.TrayIcon.MessageWindow.MouseEventReceived -= OnMouse;
        Icon.TrayIcon.MessageWindow.KeyboardEventReceived -= OnKeyboard;
        _show = _exit = null;
    }

    private void OnMouse(object? sender, MessageWindow.MouseEventReceivedEventArgs e)
    {
        if (e.MouseEvent == MouseEvent.IconRightMouseUp) RequestMenu(e.Point);
    }

    private void OnKeyboard(object? sender, MessageWindow.KeyboardEventReceivedEventArgs e)
    {
        if (e.KeyboardEvent == KeyboardEvent.ContextMenu) RequestMenu(e.Point);
    }

    // Version 4 packs signed screen coordinates into two 16-bit fields.
    // Restore their signs on monitors left of or above the primary display.
    internal static System.Drawing.Point MenuPosition(System.Drawing.Point point, IconVersion version) =>
        version == IconVersion.Vista ? new(unchecked((short)point.X), unchecked((short)point.Y)) : point;

    private void RequestMenu(System.Drawing.Point position)
    {
        // Some shells send both mouse-up and context-menu notifications.
        if (Interlocked.Exchange(ref _pending, 1) != 0) return;
        if (_dispatcher?.TryEnqueue(() =>
        {
            try
            {
                if (_show is not { } show || _exit is not { } exit || !Icon.IsCreated) return;
                var menu = Create(show, exit, populate);
                var handle = Icon.TrayIcon.WindowHandle;
                WindowsController.SetForegroundWindow(handle);
                var point = MenuPosition(position, Icon.TrayIcon.Version);
                menu.Show(handle, point.X, point.Y);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Tray menu unavailable ({ex.GetType().Name})");
            }
            finally { Interlocked.Exchange(ref _pending, 0); }
        }) != true) Interlocked.Exchange(ref _pending, 0);
    }

    internal static PopupMenu Create(ICommand show, ICommand exit, Action<ICollection<PopupItem>> fill)
    {
        var menu = new PopupMenu();
        menu.Items.Add(new PopupMenuItem(LocalizationManager.Text("tray.show_app"), (_, _) => show.Execute(null)));
        fill(menu.Items);
        menu.Items.Add(new PopupMenuSeparator());
        menu.Items.Add(new PopupMenuItem(LocalizationManager.Text("tray.exit_app"), (_, _) => exit.Execute(null)));
        return menu;
    }
}
