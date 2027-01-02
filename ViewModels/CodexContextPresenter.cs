#if WINDOWS_PROJECTS || MAC_PERSONAL
using System;

namespace AIUsageMonitor.Views;

internal readonly record struct CodexContextPrompt(
    string Action, string Title, string Body, string Accept, string Cancel)
{
    public override string ToString() => nameof(CodexContextPrompt);
}

internal static class CodexContextPresenter
{
    internal static CodexContextPrompt? Describe(string? nickname, bool anonymous,
        Func<string?, string?> safeName, Func<string, string> text)
    {
        if (anonymous)
            return null;

        ArgumentNullException.ThrowIfNull(safeName);
        ArgumentNullException.ThrowIfNull(text);

        string accountLabel = safeName(nickname) is { } valid && !string.IsNullOrWhiteSpace(valid)
            ? valid
            : text("external_chats.registered");

        return new CodexContextPrompt(
            text("external_chats.context_action"),
            text("external_chats.context_title"),
            string.Format(text("external_chats.context_body"), accountLabel),
            text("external_chats.context_accept"),
            text("common.cancel"));
    }
}
#endif
