using System.Diagnostics;
using AIUsageMonitor.Services;

internal static class LaunchChoiceTests
{
    internal static void Run()
    {
        var selected = Guid.NewGuid();
        var other = Guid.NewGuid();
        var list = $"Saved conversations: 2\n{selected}  480.0 KB  2027-01-01 14:26  idle   private\n" +
            $"{other}  8.0 MB  2027-01-01 14:30  active   private";
        var preview = $"Matched 1 conversation(s) to delete (480.0 KB on disk):\n" +
            $"  {selected}  480.0 KB  2027-01-01  main  private\nDry run only; no changes made.";
        if (!AgyConversations.Ids(list, false).SequenceEqual([selected]) ||
            !AgyConversations.OnlyTarget(preview, selected) ||
            AgyConversations.OnlyTarget(preview, other) || AgyConversations.OnlyTarget(preview + "\n" + preview, selected)
            || AgyConversations.OnlyTarget(preview.Replace("Matched 1", "Matched 2"), selected))
            throw new Exception("Wrong conversation scope");

        var models = TerminalLaunchOptions.AgyModelIds("ID  NAME\n\u001b[Kgemini-test   Gemini Test\n" +
            "  * gemini-test\tDuplicate\nother-1.2-high  Other\n--flag  invalid\nWarning: failed\n");
        if (!models.SequenceEqual(["gemini-test", "other-1.2-high"])) throw new Exception("Wrong model list");

        static string[] Args(AiProvider provider, TerminalLaunchOptions option)
        {
            var start = new ProcessStartInfo();
            option.AppendTo(start, provider);
            return start.ArgumentList.ToArray();
        }
        if (Args(AiProvider.Codex, new()).Length != 0 ||
            !Args(AiProvider.Codex, new("test", selected)).SequenceEqual(["--model", "test", "resume", selected.ToString("D")]) ||
            !Args(AiProvider.Antigravity, new("test", selected)).SequenceEqual(["--model", "test", "--conversation", selected.ToString("D")]) ||
            !Args(AiProvider.GeminiApi, new(Conversation: selected)).SequenceEqual(["--conversation", selected.ToString("D")]))
            throw new Exception("Invalid launch parameters");
        foreach (var opt in new TerminalLaunchOptions[] { new("--flag"), new("a\nb"), new("a b"),
            new(Conversation: Guid.Empty) })
        {
            try { Args(AiProvider.Codex, opt); throw new Exception("Invalid option accepted"); }
            catch (InvalidDataException) { }
        }
        var now = DateTimeOffset.UtcNow;
        var last = new TerminalConversation(selected, now);
        var older = new TerminalConversation(other, now.AddDays(-1));
        foreach (var provider in new[] { AiProvider.Antigravity, AiProvider.GeminiApi })
        {
            var empty = new TerminalConversationChoices(provider, []);
            if (empty.HasLatest || empty.Selected(1, forLaunch: true) != null)
                throw new Exception("Unverified latest conversation was available");
            var choices = new TerminalConversationChoices(provider,
                [older, new(Guid.Empty, now.AddDays(1)), last with { UpdatedAt = now.AddDays(-2) }, last]);
            var latest = choices.Selected(1, forLaunch: true);
            if (!choices.HasLatest || choices.Rows.Count != 2 || latest != last ||
                choices.Selected(0, forLaunch: true) != null || choices.Selected(1) != null ||
                choices.Selected(2) != last || choices.Selected(3) != older || choices.Selected(4) != null ||
                !Args(provider, new(Conversation: latest.Id)).SequenceEqual(["--conversation", selected.ToString("D")]))
                throw new Exception("Latest alias or dated conversation resolved to the wrong row");
            var remaining = new TerminalConversationChoices(provider, choices.Rows.Where(item => item.Id != selected));
            if (remaining.Selected(1, forLaunch: true) != older || remaining.Selected(3, forLaunch: true) != null)
                throw new Exception("Deletion retained the old latest conversation");
            var cleared = new TerminalConversationChoices(provider, remaining.Rows.Where(item => item.Id != other));
            if (cleared.HasLatest || cleared.Selected(1, forLaunch: true) != null)
                throw new Exception("Last deletion left an available shortcut");
        }
        foreach (var provider in new[] { AiProvider.Codex, AiProvider.OpenAiApi })
        {
            var choices = new TerminalConversationChoices(provider, [older, last]);
            if (choices.HasLatest || choices.Selected(1) != last || choices.Selected(2) != older)
                throw new Exception("Codex dated selections changed");
        }
        Console.WriteLine("PASS CLI models, scoped latest and dated IDs, deletion, empty history and command arguments");
    }
}
