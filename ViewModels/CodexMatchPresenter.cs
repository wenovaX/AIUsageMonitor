#if WINDOWS_PROJECTS || MAC_PERSONAL
using System;

namespace AIUsageMonitor.Views;

internal enum CodexMatchState { Unknown = 0, Matched, NeedsConnection }

internal readonly record struct CodexMatchRow(
    CodexMatchState State, string? Nickname, bool IsBusy, bool CanResume, bool IsSelected)
{
    public override string ToString() => nameof(CodexMatchRow);
}

internal readonly record struct CodexMatchCaption(string AccountLabel, string ButtonLabel)
{
    public override string ToString() => nameof(CodexMatchCaption);
}

internal static class CodexMatchPresenter
{
    internal static CodexMatchCaption? Describe(CodexMatchRow row, bool anonymous,
        Func<string?, string?> safeName, Func<string, string> text)
    {
        if (anonymous)
            return null;

        ArgumentNullException.ThrowIfNull(safeName);
        ArgumentNullException.ThrowIfNull(text);

        string accountLabel = row.State switch
        {
            CodexMatchState.Matched => safeName(row.Nickname) is { } valid && !string.IsNullOrWhiteSpace(valid)
                ? valid
                : text("external_chats.registered"),
            CodexMatchState.NeedsConnection => text("external_chats.link_required"),
            _ => text("external_chats.unverified"),
        };

        string buttonKey = row.IsBusy
            ? "external_chats.busy"
            : row.State != CodexMatchState.Matched || !row.CanResume
                ? "external_chats.locked"
                : row.IsSelected
                    ? "external_chats.selected"
                    : "discovery.select";

        return new CodexMatchCaption(accountLabel, text(buttonKey));
    }
}
#endif
