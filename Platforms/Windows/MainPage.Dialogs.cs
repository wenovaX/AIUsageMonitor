using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AIUsageMonitor;

// WinUI accepts one ContentDialog per root. Reserve it before ShowAsync,
// including the interval before a native popup becomes visible.
internal static class WindowsDialogs
{
    private static readonly HashSet<XamlRoot> Active = [];

    internal static bool IsOpen(XamlRoot root) => Active.Contains(root) ||
        VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.IsOpen && ContainsDialog(p.Child));

    internal static bool BlocksShortcut(XamlRoot root) => Active.Contains(root) ||
        VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.IsOpen && p.Child is not Microsoft.UI.Xaml.Controls.ToolTip);

    // MAUI alerts can be hosted under an intermediate popup container.
    private static bool ContainsDialog(DependencyObject? element)
    {
        if (element == null) return false;
        if (element is ContentDialog) return true;
        int count = VisualTreeHelper.GetChildrenCount(element);
        for (int i = 0; i < count; i++)
            if (ContainsDialog(VisualTreeHelper.GetChild(element, i))) return true;
        return false;
    }

    // Null means no decision was made. None is an actual dismissal.
    internal static async Task<ContentDialogResult?> TryShowAsync(ContentDialog dialog, bool closing = false)
    {
        try
        {
            if (dialog.XamlRoot is not { } root || IsOpen(root) || !Active.Add(root)) return null;
            try
            {
                dialog.RequestedTheme = AppPalette.IsLight ? ElementTheme.Light : ElementTheme.Dark;
                return await dialog.ShowAsync();
            }
            finally { Active.Remove(root); }
        }
        catch (Exception ex)
        {
            if (closing) SessionLog.Record(SessionEvent.CloseFailed, ex);
            else SessionLog.Record(SessionEvent.UiCallbackFailed, ex, operation: UiOperation.Dialog);
            return null;
        }
    }
}

public partial class MainPage
{
    private async Task ShowWindowsNoticeAsync(string title, string message)
    {
        try
        {
            if (_refresh.Stopping || _platformWindow?.Content?.XamlRoot is not { } root) return;
            await WindowsDialogs.TryShowAsync(new ContentDialog
            {
                XamlRoot = root,
                Title = title,
                CloseButtonText = LocalizationManager.Text("common.ok"),
                Content = new Microsoft.UI.Xaml.Controls.ScrollViewer
                {
                    MaxHeight = 320,
                    Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }
                }
            });
        }
        catch (Exception ex) { SessionLog.Record(SessionEvent.UiCallbackFailed, ex, operation: UiOperation.Dialog); }
    }
}
