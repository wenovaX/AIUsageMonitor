using AIUsageMonitor.Views;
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

    private static bool IsWorkspaceShortcut(VirtualKey key, bool control, bool shift, bool other, bool blocked)
    {
        if (blocked || other) return false;
        if (key == VirtualKey.F5) return !control && !shift;
        if (!control) return false;
#if WINDOWS_PROJECTS
        if (key == VirtualKey.T && shift) return true;
#endif
        return key == VirtualKey.R && !shift;
    }

    private static bool IsEditing(DependencyObject? element)
    {
        for (var current = element; current != null; current = VisualTreeHelper.GetParent(current))
            if (current is U.TextBox or U.PasswordBox or U.RichEditBox or U.AutoSuggestBox) return true;
        return false;
    }

    private bool TryWorkspaceShortcut(KeyRoutedEventArgs e, WorkspaceHomeView target)
    {
        if (_platformWindow?.Content.XamlRoot is not { } root ||
            !IsWorkspaceShortcut(e.Key, ModifierDown(VirtualKey.Control), ModifierDown(VirtualKey.Shift),
                ModifierDown(VirtualKey.Menu) || ModifierDown(VirtualKey.LeftWindows) || ModifierDown(VirtualKey.RightWindows),
                AccountMenuOverlay.IsVisible || Navigation.ModalStack.Count > 0 || IsBusy))
            return false;

        if (IsEditing(e.OriginalSource as DependencyObject) ||
            IsEditing(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) as DependencyObject) ||
            VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.IsOpen && p.Child is not U.ToolTip))
            return false;

#if WINDOWS_PROJECTS
        if (e.Key == VirtualKey.T)
        {
            if (target.SelectedTerminal is not { } key || _directory.Find(key.Provider, key.Id) is not { } account ||
                account is Models.CloudAccount { AgyNeedsRelink: true }) return false;
            e.Handled = true;
            _ = target.OpenSelectedTerminalAsync();
            return true;
        }
#endif
        if (!target.AllowsRefreshShortcut) return false;
        e.Handled = true;
        _ = target.RefreshAllAsync();
        return true;
    }
}
