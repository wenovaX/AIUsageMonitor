using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    internal void ClearMacHover()
    {
        foreach (var tile in _tiles.Values) tile.ClearMacHover();
    }

    private void ApplyMacDetailInset(UIKit.UIScrollView scroll)
    {
        var inset = scroll.ContentInset;
        inset.Bottom = (System.Runtime.InteropServices.NFloat)_detailScrollInset;
        scroll.ContentInset = inset;
        var offset = scroll.ContentOffset;
        var max = Math.Max(0, scroll.ContentSize.Height - scroll.Bounds.Height + inset.Bottom);
        if (offset.Y > max) scroll.SetContentOffset(new CoreGraphics.CGPoint(offset.X, max), false);
    }

    private void ConfigureMacWorkspace()
    {
        // Catalyst otherwise waits to distinguish a tap from the start of a drag.
        AccountScroll.HandlerChanged += (_, _) =>
        {
            if (AccountScroll.Handler?.PlatformView is UIKit.UIScrollView scroll)
            {
                scroll.DelaysContentTouches = false;
                ApplyMacDetailInset(scroll);
            }
        };
        AgyMetadata.Clicked += async (_, _) =>
        {
            if (SelectedAccount() is { Provider: AiProvider.Antigravity } account && BindingContext is MainPage page)
            {
                await page.ConnectGoogleMetadataAsync(account.Id);
                RenderDetail();
            }
        };
        AgyConnect.Clicked += async (_, _) =>
        {
            if (SelectedAccount() is { Provider: AiProvider.Antigravity } account && BindingContext is MainPage page)
            {
                await page.ConnectAgyAsync(account.Id);
                RenderDetail();
            }
        };

    }
}
