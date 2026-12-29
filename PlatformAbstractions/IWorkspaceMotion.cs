namespace AIUsageMonitor.PlatformAbstractions;

// Animation is presentation-only. The view owns visibility, focus and selection.
internal interface IWorkspaceMotion
{
    void Reveal(VisualElement element, double seconds, int x, int y, float opacity);
    Task HideAsync(VisualElement element, int y);
}
