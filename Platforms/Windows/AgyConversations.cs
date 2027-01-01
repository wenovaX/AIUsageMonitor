#if WINDOWS_PROJECTS
using System.Text.RegularExpressions;
using AIUsageMonitor.PlatformImplementations;

namespace AIUsageMonitor.Services;

// "agy conversations list" is account-wide. Its untrusted title column must
// never determine which workspace a conversation belongs to.
internal static class AgyConversations
{
    private const string Row = @"^\s*(?<id>[0-9a-fA-F-]{36})\s+[\d.]+\s+[KMGT]?i?B\s+\d{4}-\d\d-\d\d\s+";
    private static readonly Regex Idle = new(Row + @"\d\d:\d\d\s+idle(?:\s|$)", RegexOptions.NonBacktracking);
    private static readonly Regex Main = new(Row + @"main(?:\s|$)", RegexOptions.NonBacktracking);

    internal static IEnumerable<Guid> Ids(string output, bool preview)
    {
        if (output.Length > 4_194_304) throw new InvalidDataException();
        using var lines = new StringReader(output);
        while (lines.ReadLine() is { } line)
        {
            var row = (preview ? Main : Idle).Match(line);
            if (row.Success && Guid.TryParseExact(row.Groups["id"].Value, "D", out var id) && id != Guid.Empty)
                yield return id;
        }
    }

    internal static bool OnlyTarget(string preview, Guid target) =>
        preview.Contains("Matched 1 conversation(s) to delete", StringComparison.Ordinal) &&
        preview.Contains("Dry run only; no changes made.", StringComparison.Ordinal) &&
        Ids(preview, true).SequenceEqual([target]);

    private static async Task<string> RunAsync(string home, string? executable, CancellationToken ct,
        Guid? target = null, bool preview = true)
    {
        ct.ThrowIfCancellationRequested();
        if (TerminalSessions.IsHomeBusy(home)) throw new TerminalBusyException();
        var start = executable == null ? GeminiTerminal.Probe(home, AgyCommand.Conversations) :
            CliProcess.Antigravity(CliPlatform.Current, executable, home, AgyCommand.Conversations);
        start.Environment["NO_COLOR"] = "1";
        if (target is Guid id)
        {
            if (id == Guid.Empty) throw new InvalidDataException();
            start.ArgumentList.Add("clean");
            start.ArgumentList.Add(preview ? "--dry-run" : "--yes");
            start.ArgumentList.Add(id.ToString("D"));
        }
        else
        {
            start.ArgumentList.Add("list");
            start.ArgumentList.Add("--limit");
            start.ArgumentList.Add("0");
        }
        using var image = WindowsCliPlatform.LockTrustedAgy(start.FileName);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        return await AntigravityCliStatus.RunProcessAsync(start, timeout.Token) ?? throw new InvalidDataException();
    }

    internal static async Task<TerminalConversation[]> ListAsync(string home, string? executable,
        string folder, CancellationToken ct)
    {
        var scoped = AgyConversationIndex.Read(home, folder);
        if (scoped.Length == 0) return [];
        var idle = Ids(await RunAsync(home, executable, ct), false).ToHashSet();
        return scoped.Where(row => idle.Contains(row.Id)).ToArray();
    }

    internal static async Task DeleteAsync(string home, string? executable, string folder,
        TerminalConversation selected, Func<Task> check, CancellationToken ct)
    {
        if (!(await ListAsync(home, executable, folder, ct)).Contains(selected) ||
            !OnlyTarget(await RunAsync(home, executable, ct, selected.Id), selected.Id))
            throw new InvalidDataException();
        await check();
        if (!AgyConversationIndex.Read(home, folder).Contains(selected)) throw new InvalidDataException();
        ct.ThrowIfCancellationRequested();
        // Once confirmed and started, let the CLI finish its write before releasing
        // the account reservation, even when the picker closes.
        var result = await RunAsync(home, executable, CancellationToken.None, selected.Id, preview: false);
        if (!result.Contains("Deleted 1 conversation(s)", StringComparison.Ordinal) ||
            !Ids(result, true).SequenceEqual([selected.Id]))
            throw new InvalidDataException();
    }
}
#endif
