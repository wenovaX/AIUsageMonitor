using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

// Keep a native button for keyboard and screen reader support on both platforms.
// Store builds keep the XAML type without the terminal-specific artwork.
public sealed partial class AgentLaunchButton : Button
{
#if MAC_PERSONAL || WINDOWS_PROJECTS
    private const double GlintDuration = .72;
    private AiProvider? _provider;
    private Color? _tint;
    private string? _paintedTitle;

    internal partial void Present(AiProvider provider, bool reveal);
#endif
}
