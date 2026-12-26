namespace AIUsageMonitor.Views;

public sealed class WorkspaceNavButton : Button { }

#if MACCATALYST
internal sealed class WorkspaceNavButtonHandler : Microsoft.Maui.Handlers.ButtonHandler
{
    protected override UIKit.UIButton CreatePlatformView() => new NavigationButton();

    // With keyboard navigation off, Catalyst can find no focusable control on launch
    // and repeatedly scan every tile. Offer the persistent workspace button as a
    // candidate without requesting focus or interrupting text input.
    private sealed class NavigationButton : UIKit.UIButton
    {
        public override bool CanBecomeFocused => Enabled && !Hidden && UserInteractionEnabled;
    }
}
#endif
