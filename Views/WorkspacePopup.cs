namespace AIUsageMonitor.Views;

public sealed class WorkspacePopup : Border
{
    private int _transition;

    internal async Task DismissAsync(VisualElement overlay)
    {
        int transition = ++_transition;
        // Release the pointer before fading. Reopening invalidates this close.
        overlay.InputTransparent = true;
        await WorkspaceMotion.ClosePopupAsync(this);
        if (_transition == transition) overlay.IsVisible = false;
    }

    public void Reveal(bool fromRight = false)
    {
        _transition++;
        if (Parent is VisualElement overlay) overlay.InputTransparent = false;
        Opacity = 1;
        WorkspaceMotion.OpenPopup(this, fromRight);
    }
}
