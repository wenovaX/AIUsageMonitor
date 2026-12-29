using AIUsageMonitor.Localization;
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
        ExtraInfo.HandlerChanged += (_, _) =>
        {
            _googleMenuTarget = null;
            if (ExtraInfo.Handler != null) UpdateAntigravityActions(SelectedAccount());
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

    private (string Id, bool Linked)? _googleMenuTarget;

    private void UpdateAntigravityActions(ProviderAccount? account)
    {
        AgyConnect.IsVisible = ExtraInfo.IsVisible = account?.Descriptor.Connection == ProviderConnection.Antigravity;
        if (account is not { Provider: AiProvider.Antigravity }) return;

        AgyConnect.Text = LocalizationManager.Text(account.AgyLinked ? "workspace.agy_relink" : "workspace.agy_link");
        var target = (account.Id, Linked: account.HasGoogleLogin);
        if (ExtraInfo.Handler?.PlatformView is not UIKit.UIButton button || _googleMenuTarget == target) return;

        // The native menu may outlive its drawer. Bind it to the account shown when it opened.
        var owner = new WeakReference<WorkspaceHomeView>(this);
        var link = UIKit.UIAction.Create(
            LocalizationManager.Text(target.Linked ? "workspace.google_relink" : "workspace.google_link"),
            UIKit.UIImage.GetSystemImage("link"), null, async _ =>
            {
                if (owner.TryGetTarget(out var view)) await view.LinkGoogleAsync(target);
            });
        if (OperatingSystem.IsMacCatalystVersionAtLeast(16))
            link.Subtitle = LocalizationManager.Text("workspace.plan_credits");
        button.Menu = UIKit.UIMenu.Create([link]);
        button.ShowsMenuAsPrimaryAction = true;
        _googleMenuTarget = target;
    }

    private async Task LinkGoogleAsync((string Id, bool Linked) target)
    {
        if (!IsLoaded || !IsVisible || _windowHidden || _selected != _presentedAccount ||
            _selected != (AiProvider.Antigravity, target.Id) || _googleMenuTarget != target ||
            BindingContext is not MainPage page) return;

        await page.ConnectGoogleMetadataAsync(target.Id);
        if (_selected == (AiProvider.Antigravity, target.Id)) RenderDetail();
    }
}
