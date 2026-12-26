namespace AIUsageMonitor.Views;

public sealed class WorkspacePopup : Border
{
#if MACCATALYST
    private int _transition;
#endif

    internal async Task DismissAsync(VisualElement overlay)
    {
#if MACCATALYST
        int transition = ++_transition;
        overlay.InputTransparent = true;
        await MacWorkspaceMotion.HideAsync(this, -3);
        if (_transition != transition) return;
#else
        this.CancelAnimations();
        await Task.CompletedTask;
#endif
        overlay.IsVisible = false;
    }

    public void Reveal(bool fromRight = false)
    {
#if MACCATALYST
        _transition++;
        if (Parent is VisualElement overlay) overlay.InputTransparent = false;
        Opacity = 1;
        MacWorkspaceMotion.Reveal(this, CardMotion.Popup, fromRight ? 6 : 0, fromRight ? 0 : -5, .55f);
#else
        this.CancelAnimations();
#if WINDOWS
        if (!CardMotion.Enabled)
        {
            TranslationX = 0;
            TranslationY = 0;
            Opacity = 1;
            return;
        }
#endif
        TranslationX = fromRight ? 18 : 0;
        TranslationY = fromRight ? -3 : -7;
        Opacity = 0;
        _ = this.TranslateToAsync(0, 0, fromRight ? 230u : 170u, Easing.CubicOut);
        _ = this.FadeToAsync(1, fromRight ? 185u : 140u, Easing.CubicOut);
#endif
    }
}
