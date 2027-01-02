using System.Collections;
using AIUsageMonitor.Views;

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static Guid SyntheticGuid(int value) =>
    new(value, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1);

static ExternalConversationRow Row(
    ExternalConversationSource source,
    int scope,
    int id,
    DateTimeOffset updatedAt,
    string? title,
    bool isBusy = false) =>
    new(new ExternalConversationKey(source, SyntheticGuid(scope), SyntheticGuid(id)), updatedAt, title, isBusy);

var t1 = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
var t2 = t1.AddMinutes(5);
var t3 = t2.AddMinutes(5);

// 1. Initial state.
{
    var list = new ExternalConversationList();
    Check(list.Rows.Count == 0, "Initial rows should be empty");
    Check(list.Selected is null, "Initial selection should be null");
    Check(!list.TrySelect(new ExternalConversationKey(ExternalConversationSource.CodexCli, SyntheticGuid(1), SyntheticGuid(1)), t1),
        "Selecting from empty list should fail");
    list.ClearSelection();
    Check(list.Rows.Count == 0 && list.Selected is null, "ClearSelection on empty list should be a no-op");
    Console.WriteLine("PASS initial state");
}

// 2. Same ID, title, and timestamp across scopes and sources; reorder preserves selected key.
{
    var list = new ExternalConversationList();
    var sameTitle = "Shared synthetic title";
    var initial = new[]
    {
        Row(ExternalConversationSource.AntigravityCli, 2, 10, t1, sameTitle),
        Row(ExternalConversationSource.CodexCli, 2, 10, t1, sameTitle),
        Row(ExternalConversationSource.CodexAppOrIde, 2, 10, t1, sameTitle),
        Row(ExternalConversationSource.AntigravityCli, 1, 10, t1, sameTitle),
        Row(ExternalConversationSource.CodexCli, 1, 10, t1, sameTitle),
        Row(ExternalConversationSource.CodexAppOrIde, 1, 10, t1, sameTitle),
    };

    list.Replace(initial, anonymous: false);
    Check(list.Rows.Count == 6, "All distinct (source, scope, id) keys should be preserved");

    var expectedInitialOrder = new[]
    {
        (ExternalConversationSource.CodexAppOrIde, 1),
        (ExternalConversationSource.CodexAppOrIde, 2),
        (ExternalConversationSource.CodexCli, 1),
        (ExternalConversationSource.CodexCli, 2),
        (ExternalConversationSource.AntigravityCli, 1),
        (ExternalConversationSource.AntigravityCli, 2),
    };
    for (int i = 0; i < expectedInitialOrder.Length; i++)
    {
        Check(list.Rows[i].Key.Source == expectedInitialOrder[i].Item1 &&
              list.Rows[i].Key.ScopeId == SyntheticGuid(expectedInitialOrder[i].Item2),
            $"Unexpected sort order at index {i}");
    }

    var target = list.Rows[1];
    Check(target.Key == new ExternalConversationKey(ExternalConversationSource.CodexAppOrIde, SyntheticGuid(2), SyntheticGuid(10)),
        "Target before reorder should be index 1 (CodexAppOrIde, scope 2)");
    Check(list.TrySelect(target.Key, target.UpdatedAt), "Selecting target before reorder should succeed");
    Check(list.Selected == target, "Selected row should match target before reorder");

    var inserted = Row(ExternalConversationSource.CodexAppOrIde, 1, 11, t2, sameTitle);
    list.Replace([inserted, .. initial], anonymous: false);

    Check(list.Rows.Count == 7, "Inserted row should appear in list");
    Check(list.Rows[0] == inserted, "Inserted newer row should sort to index 0");
    Check(list.Rows[1].Key.ScopeId == SyntheticGuid(1), "Previous index 1 should now hold scope 1");
    Check(list.Rows[2] == target, "Original target should shift to index 2");
    Check(list.Selected == target && list.Selected.Key == target.Key,
        "Selected key must remain bound to original target after reorder");

    // Same key/timestamp/non-busy with updated title refreshes Selected to the new row instance.
    var renamed = target with { Title = "Updated synthetic title" };
    list.Replace([inserted, .. initial.Where(r => r.Key != target.Key), renamed], anonymous: false);
    Check(list.Selected == renamed && list.Selected.Title == "Updated synthetic title",
        "Selection should track the new row instance when key, timestamp, and availability match");

    Console.WriteLine("PASS duplicate title/id/time preservation and reorder selection stability (index 1 -> index 2, same key)");
}

// 3. Conflicts, exact duplicates, invalid rows, tie-breakers, and reversed input order.
{
    var conflictTitle = new ExternalConversationKey(ExternalConversationSource.CodexAppOrIde, SyntheticGuid(1), SyntheticGuid(100));
    var conflictTime = new ExternalConversationKey(ExternalConversationSource.CodexCli, SyntheticGuid(1), SyntheticGuid(101));
    var conflictBusy = new ExternalConversationKey(ExternalConversationSource.AntigravityCli, SyntheticGuid(1), SyntheticGuid(102));
    var duplicateThenConflictThenOriginal = new ExternalConversationKey(ExternalConversationSource.CodexCli, SyntheticGuid(2), SyntheticGuid(103));
    var validWithInvalidSameKey = Row(ExternalConversationSource.CodexAppOrIde, 3, 200, t2, "Valid survives invalid");

    var input = new[]
    {
        // Valid rows including exact duplicate and tie-breaker pairs.
        Row(ExternalConversationSource.CodexAppOrIde, 3, 201, t2, null),
        Row(ExternalConversationSource.CodexAppOrIde, 3, 201, t2, null),
        Row(ExternalConversationSource.CodexAppOrIde, 3, 202, t2, ""),
        Row(ExternalConversationSource.CodexAppOrIde, 3, 203, t2, "  padded  "),
        Row(ExternalConversationSource.CodexAppOrIde, 3, 204, t3, "Newer"),
        Row(ExternalConversationSource.CodexAppOrIde, 4, 200, t2, "Higher scope"),
        validWithInvalidSameKey,
        // Invalid rows (must be ignored and must not taint valid rows with the same key).
        validWithInvalidSameKey with { UpdatedAt = DateTimeOffset.UnixEpoch },
        new ExternalConversationRow(new ExternalConversationKey((ExternalConversationSource)0, SyntheticGuid(1), SyntheticGuid(1)), t2, "Bad enum 0", false),
        new ExternalConversationRow(new ExternalConversationKey((ExternalConversationSource)99, SyntheticGuid(1), SyntheticGuid(2)), t2, "Bad enum 99", false),
        new ExternalConversationRow(new ExternalConversationKey(ExternalConversationSource.CodexCli, Guid.Empty, SyntheticGuid(3)), t2, "Empty scope", false),
        new ExternalConversationRow(new ExternalConversationKey(ExternalConversationSource.CodexCli, SyntheticGuid(1), Guid.Empty), t2, "Empty id", false),
        Row(ExternalConversationSource.AntigravityCli, 1, 4, DateTimeOffset.UnixEpoch, "Epoch UTC"),
        Row(ExternalConversationSource.AntigravityCli, 1, 5, new DateTimeOffset(1970, 1, 1, 9, 0, 0, TimeSpan.FromHours(9)), "Epoch +09:00"),
        Row(ExternalConversationSource.AntigravityCli, 1, 6, DateTimeOffset.UnixEpoch.AddTicks(-1), "Before epoch"),
        // Conflicted keys (all rows for each key must be excluded).
        new ExternalConversationRow(conflictTitle, t1, "Title A", false),
        new ExternalConversationRow(conflictTitle, t1, "", false),
        new ExternalConversationRow(conflictTitle, t1, null, false),
        new ExternalConversationRow(conflictTime, t1, "Same title", false),
        new ExternalConversationRow(conflictTime, t2, "Same title", false),
        new ExternalConversationRow(conflictBusy, t1, "Same title", false),
        new ExternalConversationRow(conflictBusy, t1, "Same title", true),
        new ExternalConversationRow(duplicateThenConflictThenOriginal, t1, "Original", false),
        new ExternalConversationRow(duplicateThenConflictThenOriginal, t1, "Original", false),
        new ExternalConversationRow(duplicateThenConflictThenOriginal, t1, "Divergent", false),
        new ExternalConversationRow(duplicateThenConflictThenOriginal, t1, "Original", false),
    };

    var forward = new ExternalConversationList();
    forward.Replace(input, anonymous: false);

    var reversed = new ExternalConversationList();
    reversed.Replace(input.Reverse(), anonymous: false);

    Check(forward.Rows.SequenceEqual(reversed.Rows), "Forward and reversed inputs must produce identical sorted rows");
    Check(forward.Rows.Count == 6, $"Expected 6 valid unique rows, got {forward.Rows.Count}");

    var expectedKeys = new[]
    {
        new ExternalConversationKey(ExternalConversationSource.CodexAppOrIde, SyntheticGuid(3), SyntheticGuid(204)),
        new ExternalConversationKey(ExternalConversationSource.CodexAppOrIde, SyntheticGuid(3), SyntheticGuid(200)),
        new ExternalConversationKey(ExternalConversationSource.CodexAppOrIde, SyntheticGuid(3), SyntheticGuid(201)),
        new ExternalConversationKey(ExternalConversationSource.CodexAppOrIde, SyntheticGuid(3), SyntheticGuid(202)),
        new ExternalConversationKey(ExternalConversationSource.CodexAppOrIde, SyntheticGuid(3), SyntheticGuid(203)),
        new ExternalConversationKey(ExternalConversationSource.CodexAppOrIde, SyntheticGuid(4), SyntheticGuid(200)),
    };
    Check(forward.Rows.Select(r => r.Key).SequenceEqual(expectedKeys), "Tie-breaker sort order mismatch");
    Check(forward.Rows[2].Title is null && forward.Rows[3].Title == "" && forward.Rows[4].Title == "  padded  ",
        "Titles must be preserved without trimming or substitution");

    // Verify conflicted keys stay excluded and cannot be selected.
    foreach (var badKey in new[] { conflictTitle, conflictTime, conflictBusy, duplicateThenConflictThenOriginal })
        Check(!forward.TrySelect(badKey, t1), "Conflicted key must not be selectable");

    Console.WriteLine("PASS conflict exclusion, deduplication, invalid filtering, and input-order invariance");
}

// 4. Busy transition, release without auto-reselect, timestamp change, stale click, fresh click, rejection clears selection.
{
    var list = new ExternalConversationList();
    var primary = Row(ExternalConversationSource.CodexCli, 1, 50, t1, "Primary");
    var secondary = Row(ExternalConversationSource.CodexCli, 1, 51, t1, "Secondary", isBusy: true);
    list.Replace([primary, secondary], anonymous: false);

    Check(list.TrySelect(primary.Key, t1), "Initial selection of available row should succeed");

    // Rejection when clicking a busy row clears the previous selection.
    Check(!list.TrySelect(secondary.Key, t1), "Selecting busy row should be rejected");
    Check(list.Selected is null, "Rejected busy click must clear previous selection");

    // Select again, then transition selected row to busy via Replace.
    Check(list.TrySelect(primary.Key, t1), "Re-selecting primary should succeed");
    list.Replace([primary with { IsBusy = true }, secondary], anonymous: false);
    Check(list.Rows.Count == 2 && list.Rows[0].IsBusy, "Busy row must remain visible in Rows");
    Check(list.Selected is null, "Selected row turning busy must clear selection");
    Check(!list.TrySelect(primary.Key, t1), "Busy row click must be rejected");

    // Busy released -> must NOT auto-reselect.
    list.Replace([primary, secondary], anonymous: false);
    Check(list.Selected is null, "Released row must not be auto-selected");
    Check(list.TrySelect(primary.Key, t1), "Selecting released row explicitly should succeed");

    // Timestamp changes -> clears selection; stale click rejected; returning to old timestamp does not auto-reselect.
    var updated = primary with { UpdatedAt = t2 };
    list.Replace([updated, secondary], anonymous: false);
    Check(list.Selected is null, "Timestamp change must clear selection");
    Check(!list.TrySelect(primary.Key, t1), "Stale timestamp click must be rejected");

    list.Replace([primary, secondary], anonymous: false);
    Check(list.Selected is null, "Returning to earlier timestamp must not auto-reselect");

    list.Replace([updated, secondary], anonymous: false);
    Check(list.TrySelect(updated.Key, t2), "Selecting latest row explicitly should succeed");
    Check(list.Selected == updated, "Selected should hold latest row");

    // Rejection for nonexistent key clears previous selection.
    var missingKey = new ExternalConversationKey(ExternalConversationSource.CodexCli, SyntheticGuid(9), SyntheticGuid(9));
    Check(!list.TrySelect(missingKey, t2), "Missing key click should be rejected");
    Check(list.Selected is null, "Rejected missing key click must clear previous selection");

    // Same instant represented with a different offset matches via DateTimeOffset equality.
    var t2Plus9 = t2.ToOffset(TimeSpan.FromHours(9));
    Check(list.TrySelect(updated.Key, t2Plus9), "Same UTC instant should match TrySelect");
    Check(list.Selected == updated, "Selected should hold matching row");

    // Deletion clears selection; reappearance does not auto-reselect.
    list.Replace([secondary], anonymous: false);
    Check(list.Selected is null, "Deleted selected row must clear selection");
    list.Replace([updated, secondary], anonymous: false);
    Check(list.Selected is null, "Reappearing row must not be auto-selected");

    Console.WriteLine("PASS busy transition/release, timestamp change, stale click rejection, and explicit reselect");
}

// 5. Anonymous mode never enumerates input, clears immediately, and does not restore previous state on return.
{
    var list = new ExternalConversationList();
    var previous = Row(ExternalConversationSource.AntigravityCli, 1, 77, t1, "Before anonymous");
    list.Replace([previous], anonymous: false);
    Check(list.TrySelect(previous.Key, t1), "Pre-anonymous selection should succeed");

    list.Replace(new ThrowingEnumerable(), anonymous: true);
    Check(list.Rows.Count == 0 && list.Selected is null, "Anonymous replace must clear rows and selection without enumerating");

    list.Replace([], anonymous: false);
    Check(list.Rows.Count == 0 && list.Selected is null, "Exiting anonymous mode with empty input must stay empty");

    var after = previous with { Title = "After anonymous" };
    list.Replace([after], anonymous: false);
    Check(list.Rows.Count == 1 && list.Rows[0] == after, "Exiting anonymous mode populates only from new input");
    Check(list.Selected is null, "Previous selection must not return automatically after exiting anonymous mode");

    Console.WriteLine("PASS anonymous mode short-circuit and clean recovery");
}

// 6. Single enumeration, caller array mutation isolation, read-only list surface, empty list, ClearSelection.
{
    var item1 = Row(ExternalConversationSource.CodexAppOrIde, 1, 80, t1, "Item 1");
    var item2 = Row(ExternalConversationSource.CodexCli, 1, 81, t2, "Item 2");
    var source = new SinglePassEnumerable([item1, item2]);

    var list = new ExternalConversationList();
    list.Replace(source, anonymous: false);
    Check(source.EnumerationCount == 1, $"Expected exactly 1 enumeration, got {source.EnumerationCount}");
    Check(list.Rows.Count == 2, "Single-pass input should populate all valid rows");

    var buffer = new[] { item1, item2 };
    list.Replace(buffer, anonymous: false);
    Check(list.TrySelect(item1.Key, t1), "Selecting item 1 should succeed");
    buffer[0] = item2 with { Title = "Mutated caller buffer" };
    Array.Clear(buffer);
    Check(list.Rows.Count == 2 && list.Rows[0] == item1 && list.Rows[1] == item2 && list.Selected == item1,
        "Mutating caller array must not affect list rows or selection");

    bool threwReadOnly = false;
    try { ((IList<ExternalConversationRow>)list.Rows).Clear(); }
    catch (NotSupportedException) { threwReadOnly = true; }
    Check(threwReadOnly, "Rows surface must not allow caller mutation");

    list.ClearSelection();
    Check(list.Selected is null && list.Rows.Count == 2, "ClearSelection must keep rows intact");

    list.Replace([], anonymous: false);
    Check(list.Rows.Count == 0 && list.Selected is null, "Replacing with empty list must clear rows and selection");

    Console.WriteLine("PASS single enumeration, array mutation isolation, read-only guard, ClearSelection, and empty replace");
}

// 7. A login can change while the conversation and its timestamp stay the same.
{
    var list = new ExternalConversationList();
    var available = Row(ExternalConversationSource.CodexAppOrIde, 1, 91, t1, "Private title");
    var masked = available with { Title = null, AccountMismatch = true };
    var active = masked with { IsBusy = true };
    Check(available.CanResume && !masked.CanResume && !active.CanResume &&
          !(available with { IsBusy = true }).CanResume, "Account and busy checks must be independent");
    list.Replace([available], anonymous: false);
    Check(list.TrySelect(available.Key, t1), "Expected an initial selection");
    foreach (var blocked in new[] { masked, active, masked })
    {
        list.Replace([blocked], anonymous: false);
        Check(list.Rows.Single() == blocked && list.Selected == null,
            "Rescan must show the masked row and invalidate stale selection");
        Check(!list.TrySelect(available.Key, t1), "A stale click must not select a masked row");
    }
    list.Replace([available], anonymous: false);
    Check(list.Selected == null && list.TrySelect(available.Key, t1), "Login recovery must require a fresh click");
    list.Replace([masked], anonymous: true);
    Check(list.Selected == null && list.Rows.Count == 0, "Anonymous mode must hide masked rows too");
    Console.WriteLine("PASS masked accounts, independent busy state and stale selection on login change");
}

{
    var list = new ExternalConversationList();
    var row = Row(ExternalConversationSource.CodexCli, 1, 901, t1, "Example") with
    {
        BindingId = SyntheticGuid(101), MatchState = CodexMatchState.Matched, RegisteredNickname = "Atlas"
    };
    list.Replace([row], anonymous: false);
    Check(!list.TrySelect(row.Key, t1) && list.TrySelect(row.Key, t1, row.BindingId), "Only the displayed binding can select");
    list.Replace([row], anonymous: false);
    Check(list.Selected == row, "Unchanged binding lost selection");
    var changed = row with { BindingId = SyntheticGuid(102) };
    list.Replace([changed], anonymous: false);
    Check(list.Selected == null && !list.TrySelect(row.Key, t1, row.BindingId), "Stale matching nickname accepted");
    Check(list.TrySelect(row.Key, t1, changed.BindingId), "Reselection failed");
    list.Replace([changed with { AccountMismatch = true }], anonymous: false);
    Check(list.Selected == null && !list.TrySelect(row.Key, t1, changed.BindingId), "Matching label granted login access");
    Check(ExternalConversationRow.SafeLabel(" 별명 ") == "별명" &&
          new[] { "name@example.invalid", "x\u200Fy", "sk-abc", "abc/def", "abc\\def", "x\nz",
              row.BindingId.ToString(), new string('a', 241) }.All(x => ExternalConversationRow.SafeLabel(x) == null),
          "Unsafe nickname or title reached the search index");
    Console.WriteLine("PASS opaque binding, nickname redaction, stale click and matched-but-locked");
}

// Context can authorize a new chat but cannot unlock the original conversation.
{
    var list = new ExternalConversationList();
    var context = Row(ExternalConversationSource.CodexCli, 1, 902, t1, null) with
    {
        BindingId = SyntheticGuid(103), MatchState = CodexMatchState.Matched, RegisteredNickname = "Harbor",
        AccountMismatch = true, ContextAvailable = true
    };
    bool Click(ExternalConversationRow displayed) =>
        list.TrySelect(displayed.Key, displayed.UpdatedAt, displayed.BindingId, displayed.CanTransfer);

    foreach (var source in new[] { ExternalConversationSource.CodexCli, ExternalConversationSource.CodexAppOrIde })
    {
        var transfer = context with { Key = context.Key with { Source = source } };
        var original = transfer with { AccountMismatch = false, Title = "A title" };
        Check(transfer.CanTransfer && transfer.CanSelect && !transfer.CanResume, "Transfer unlocked the original");
        Check(!original.CanTransfer && original.CanSelect && original.CanResume, "Original login lost precedence");

        list.Replace([transfer], false);
        Check(!Click(original) && Click(transfer), "Stale resume changed into a context transfer");
        list.Replace([transfer], false);
        Check(list.Selected == transfer, "Unchanged transfer lost selection");
        list.Replace([original], false);
        Check(list.Selected == null && !Click(transfer) && Click(original), "Transfer became a direct launch");
        list.Replace([transfer], false);
        Check(list.Selected == null && !Click(original) && Click(transfer), "Direct launch became a transfer");
        var rebound = transfer with { BindingId = SyntheticGuid(104) };
        list.Replace([rebound], false);
        Check(list.Selected == null && !Click(transfer) && Click(rebound), "Stale account accepted");
        list.Replace([rebound with { IsBusy = true }], false);
        Check(list.Selected == null && !Click(rebound), "Busy transfer retained access");
        list.Replace([rebound], false);
        Check(list.Selected == null && Click(rebound), "Releasing a busy chat should require a click");
        list.Replace([rebound with { ContextAvailable = false }], false);
        Check(list.Selected == null && !Click(rebound), "Lost transfer capability retained access");
    }

    foreach (var denied in new[]
    {
        context with { ContextAvailable = false },
        context with { IsBusy = true },
        context with { MatchState = null },
        context with { MatchState = CodexMatchState.Unknown },
        context with { MatchState = CodexMatchState.NeedsConnection },
        context with { MatchState = (CodexMatchState)99 },
        context with { BindingId = Guid.Empty },
        context with { Key = context.Key with { Source = ExternalConversationSource.AntigravityCli } },
        context with { Key = context.Key with { Source = (ExternalConversationSource)99 } }
    })
    {
        list.Replace([denied], false);
        Check(!denied.CanTransfer && !denied.CanResume && !denied.CanSelect && !Click(denied) &&
            !list.TrySelect(denied.Key, t1, denied.BindingId, transfer: true), "Unverified transfer accepted");
    }
    list.Replace([context, context with { ContextAvailable = false }, context], false);
    Check(list.Rows.Count == 0 && !Click(context), "Conflicting context entries became selectable");
    list.Replace([context], false);
    Check(Click(context), "A new valid snapshot did not recover");
    list.Replace([context], true);
    Check(list.Selected == null && list.Rows.Count == 0 && !Click(context), "Anonymous transfer remained selectable");
    Console.WriteLine("PASS context eligibility, mode changes, binding, stale clicks, busy and anonymous");
}

sealed class ThrowingEnumerable : IEnumerable<ExternalConversationRow>
{
    public IEnumerator<ExternalConversationRow> GetEnumerator() =>
        throw new InvalidOperationException("Input must not be enumerated when anonymous=true");
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

sealed class SinglePassEnumerable(ExternalConversationRow[] items) : IEnumerable<ExternalConversationRow>
{
    public int EnumerationCount { get; private set; }

    public IEnumerator<ExternalConversationRow> GetEnumerator()
    {
        EnumerationCount++;
        if (EnumerationCount > 1)
            throw new InvalidOperationException("Input was enumerated more than once");
        return ((IEnumerable<ExternalConversationRow>)items).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
