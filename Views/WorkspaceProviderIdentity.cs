using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal sealed record WorkspaceProviderIdentity(string Mark, string AccentKey, Color Tag, Color ShortArc, Color LongArc, Color DrawerTint)
{
    public static WorkspaceProviderIdentity For(AiProvider provider)
    {
        var (mark, prefix) = provider switch
        {
            AiProvider.Antigravity => ("✦", "Antigravity"),
            AiProvider.Codex => (">_", "Codex"),
            AiProvider.Cursor => ("◈", "Cursor"),
            AiProvider.OpenAiApi => ("◇", "Codex"),
            AiProvider.GeminiApi => ("✧", "Antigravity"),
            _ => ("•", "")
        };
        if (prefix.Length == 0)
            return new(mark, "TextSecondary", AppPalette.Get("PopupStroke"), AppPalette.Get("TextSecondary"),
                AppPalette.Get("Warning"), AppPalette.Get("DrawerStart"));

        var accent = prefix + "Accent";
        return new(mark, accent, AppPalette.Get(prefix + "Tag"), AppPalette.Get(accent),
            AppPalette.Get(prefix + "Secondary"), AppPalette.Get(prefix + "Drawer"));
    }
}
