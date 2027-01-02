#if WINDOWS_PROJECTS || MAC_PERSONAL
using System.Text.RegularExpressions;

namespace AIUsageMonitor.Services;

// A list covers the entire user profile. Only the ID and fixed columns before
// the untrusted title are usable, always in conjunction with a folder index.
internal static class AgyConversationStatus
{
    private const string Row = @"^\s*(?<id>[0-9a-fA-F-]{36})\s+[\d.]+\s+[KMGT]?i?B\s+\d{4}-\d\d-\d\d\s+";
    private static readonly Regex Status = new(Row + @"\d\d:\d\d\s+(?<status>\S+)(?:\s|$)", RegexOptions.NonBacktracking);
    private static readonly Regex Main = new(Row + @"main(?:\s|$)", RegexOptions.NonBacktracking);

    internal static IEnumerable<Guid> Ids(string output, bool preview = false) =>
        Entries(output, preview).Where(e => e.Idle).Select(e => e.Id);

    internal static IEnumerable<(Guid Id, bool Idle)> Entries(string output, bool preview = false)
    {
        if (output.Length > 4_194_304) throw new InvalidDataException();
        using var lines = new StringReader(output);
        while (lines.ReadLine() is { } line)
        {
            var row = (preview ? Main : Status).Match(line);
            if (row.Success && Guid.TryParseExact(row.Groups["id"].Value, "D", out var id) && id != Guid.Empty)
                yield return (id, preview || row.Groups["status"].Value == "idle");
        }
    }
}
#endif
