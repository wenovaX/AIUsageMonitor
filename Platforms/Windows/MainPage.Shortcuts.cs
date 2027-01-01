using AIUsageMonitor.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using U = Microsoft.UI.Xaml.Controls;
using VirtualKey = Windows.System.VirtualKey;

namespace AIUsageMonitor;

public partial class MainPage
{
    private static bool ModifierDown(VirtualKey key) =>
        (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key) &
            Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

    private static WorkspaceShortcut? MatchWorkspaceShortcut(VirtualKey key, bool control, bool shift, bool other, bool repeat)
    {
        if (repeat || other) return null;
        return (key, control, shift) switch
        {
            (VirtualKey.F5, false, false) or (VirtualKey.R, true, false) => WorkspaceShortcut.Refresh,
#if WINDOWS_PROJECTS
            (VirtualKey.T, true, true) => WorkspaceShortcut.Terminal,
#endif
            _ => null
        };
    }

    private static bool IsEditing(DependencyObject? element)
    {
        for (var current = element; current != null; current = VisualTreeHelper.GetParent(current))
            if (current is U.TextBox or U.PasswordBox or U.RichEditBox or U.AutoSuggestBox) return true;
        return false;
    }

    private void OnWorkspacePreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || e.Key is not (VirtualKey.R or VirtualKey.T or VirtualKey.F5) ||
            _platformWindow?.Content?.XamlRoot is not { } root ||
            MatchWorkspaceShortcut(e.Key, ModifierDown(VirtualKey.Control), ModifierDown(VirtualKey.Shift),
                ModifierDown(VirtualKey.Menu) || ModifierDown(VirtualKey.LeftWindows) || ModifierDown(VirtualKey.RightWindows),
                e.KeyStatus.WasKeyDown) is not { } command)
            return;

        if (IsEditing(e.OriginalSource as DependencyObject) ||
            IsEditing(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) as DependencyObject) ||
            WindowsDialogs.BlocksShortcut(root))
            return;

        e.Handled = TryWorkspaceShortcut(command, e.Key switch
        {
            VirtualKey.F5 => RefreshSource.F5,
            VirtualKey.R => RefreshSource.CtrlR,
            _ => RefreshSource.Shortcut
        });
    }
}
