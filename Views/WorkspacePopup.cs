namespace AIUsageMonitor.Views;

public sealed class WorkspacePopup : Border
{
    public void Reveal(bool fromRight = false)
    {
        this.CancelAnimations();
#if WINDOWS
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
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
    }
}
