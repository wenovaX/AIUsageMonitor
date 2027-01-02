#if WINDOWS_PROJECTS || MAC_PERSONAL
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;

namespace AIUsageMonitor.Views;

internal enum ExternalConversationSource { CodexAppOrIde = 1, CodexCli = 2, AntigravityCli = 3 }
internal readonly record struct ExternalConversationKey(
    ExternalConversationSource Source, Guid ScopeId, Guid Id)
{
    public override string ToString() => nameof(ExternalConversationKey);
}

internal sealed record ExternalConversationRow(
    ExternalConversationKey Key, DateTimeOffset UpdatedAt, string? Title, bool IsBusy)
{
    // Closing another window only clears the busy flag. It does not grant access.
    internal bool AccountMismatch { get; init; }
    internal CodexMatchState? MatchState { get; init; }
    internal string? RegisteredNickname { get; init; }
    internal Guid BindingId { get; init; }
    internal bool ContextAvailable { get; init; }
    // A transfer starts a separate chat. It never authorizes resuming the source.
    internal bool CanResume => !AccountMismatch && !IsBusy;
    internal bool CanTransfer => ContextAvailable && !IsBusy && AccountMismatch &&
        MatchState == CodexMatchState.Matched && BindingId != Guid.Empty &&
        Key.Source is ExternalConversationSource.CodexAppOrIde or ExternalConversationSource.CodexCli;
    internal bool CanSelect => CanResume || CanTransfer;
    public override string ToString() => nameof(ExternalConversationRow);

    // The same policy applies before indexing a nickname or showing a source title.
    private static readonly Regex PrivateText = new(
        @"[@＠/\\\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|\b[a-z]:|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|[a-z0-9_-]{32}|\bsk-|AIza|Bearer\s",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string? SafeLabel(string? value) => string.IsNullOrWhiteSpace(value) ||
        value.Length > 240 || PrivateText.IsMatch(value) ? null : value.Trim();
}

internal sealed class ExternalConversationList
{
    private Dictionary<ExternalConversationKey, ExternalConversationRow> _byKey = [];

    internal IReadOnlyList<ExternalConversationRow> Rows { get; private set; } =
        ReadOnlyCollection<ExternalConversationRow>.Empty;

    internal ExternalConversationRow? Selected { get; private set; }

    internal void Replace(IEnumerable<ExternalConversationRow> rows, bool anonymous)
    {
        if (anonymous)
        {
            _byKey = [];
            Rows = ReadOnlyCollection<ExternalConversationRow>.Empty;
            Selected = null;
            return;
        }

        ArgumentNullException.ThrowIfNull(rows);

        var entries = new Dictionary<ExternalConversationKey, ExternalConversationRow?>();
        int validCount = 0;

        foreach (var row in rows)
        {
            if (row is null || !IsValid(row))
                continue;

            if (!entries.TryGetValue(row.Key, out var existing))
            {
                entries.Add(row.Key, row);
                validCount++;
            }
            else if (existing is not null && existing != row)
            {
                // Keep a tombstone so later duplicates of a conflicted key stay excluded.
                entries[row.Key] = null;
                validCount--;
            }
        }

        if (validCount == 0)
        {
            _byKey = [];
            Rows = ReadOnlyCollection<ExternalConversationRow>.Empty;
            Selected = null;
            return;
        }

        var nextRows = new ExternalConversationRow[validCount];
        var nextByKey = new Dictionary<ExternalConversationKey, ExternalConversationRow>(validCount);
        int index = 0;
        foreach (var pair in entries)
        {
            if (pair.Value is not { } row)
                continue;

            nextRows[index++] = row;
            nextByKey.Add(pair.Key, row);
        }

        Array.Sort(nextRows, CompareRows);

        ExternalConversationRow? nextSelected = null;
        if (Selected is { } previous &&
            nextByKey.TryGetValue(previous.Key, out var current) &&
            current.CanSelect &&
            current.CanTransfer == previous.CanTransfer &&
            current.BindingId == previous.BindingId &&
            current.UpdatedAt == previous.UpdatedAt)
        {
            nextSelected = current;
        }

        _byKey = nextByKey;
        Rows = Array.AsReadOnly(nextRows);
        Selected = nextSelected;
    }

    internal bool TrySelect(ExternalConversationKey key, DateTimeOffset updatedAt, Guid bindingId = default,
        bool transfer = false)
    {
        if (_byKey.TryGetValue(key, out var row) &&
            row.CanSelect &&
            row.CanTransfer == transfer &&
            row.BindingId == bindingId &&
            row.UpdatedAt == updatedAt)
        {
            Selected = row;
            return true;
        }

        Selected = null;
        return false;
    }

    internal void ClearSelection() => Selected = null;

    private static bool IsValid(ExternalConversationRow row) =>
        row.Key.Source is ExternalConversationSource.CodexAppOrIde
            or ExternalConversationSource.CodexCli
            or ExternalConversationSource.AntigravityCli &&
        row.Key.ScopeId != Guid.Empty &&
        row.Key.Id != Guid.Empty &&
        row.UpdatedAt > DateTimeOffset.UnixEpoch;

    private static int CompareRows(ExternalConversationRow left, ExternalConversationRow right)
    {
        int bySource = left.Key.Source.CompareTo(right.Key.Source);
        if (bySource != 0)
            return bySource;

        int byUpdated = right.UpdatedAt.CompareTo(left.UpdatedAt);
        if (byUpdated != 0)
            return byUpdated;

        int byScope = left.Key.ScopeId.CompareTo(right.Key.ScopeId);
        if (byScope != 0)
            return byScope;

        return left.Key.Id.CompareTo(right.Key.Id);
    }
}
#endif
