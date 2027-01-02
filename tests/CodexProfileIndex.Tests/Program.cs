using System.Collections;
using AIUsageMonitor.Services;

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static Guid SyntheticGuid(int value) =>
    new(value, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1);

static void CheckMatch(CodexProfileMatch actual, CodexProfileMatchKind kind, Guid? profileId, string message) =>
    Check(actual.Kind == kind && actual.ProfileId == profileId,
        $"{message}: expected ({kind}, hasId={profileId.HasValue}), got ({actual.Kind}, hasId={actual.ProfileId.HasValue})");

var p1 = SyntheticGuid(1);
var p2 = SyntheticGuid(2);
var p3 = SyntheticGuid(3);
var p4 = SyntheticGuid(4);

// 1. Cross-user / cross-workspace separation (never mix UserId and AccountId).
{
    var index = new CodexProfileIndex(
    [
        new(p1, "user-1", "ws-1"),
        new(p2, "user-1", "ws-2"),
        new(p3, "user-2", "ws-1"),
    ], complete: true);

    CheckMatch(index.Find("user-1", "ws-1"), CodexProfileMatchKind.Unique, p1, "P1 lookup");
    CheckMatch(index.Find("user-1", "ws-2"), CodexProfileMatchKind.Unique, p2, "P2 lookup");
    CheckMatch(index.Find("user-2", "ws-1"), CodexProfileMatchKind.Unique, p3, "P3 lookup");
    CheckMatch(index.Find("user-2", "ws-2"), CodexProfileMatchKind.Missing, null, "Unpaired (U2,W2) must be Missing");
    Console.WriteLine("PASS cross-user/workspace isolation (P2 Unique, U2/W2 Missing)");
}

// 2. Deduplication, Ambiguous on second distinct profile, rebuild recovery, and order invariance.
{
    var repeated = new CodexProfileCandidate[]
    {
        new(p1, "user-1", "ws-1"),
        new(p1, "user-1", "ws-1"),
        new(p2, "user-1", "ws-2"),
    };
    var withDuplicate = new CodexProfileCandidate[]
    {
        new(p1, "user-1", "ws-1"),
        new(p1, "user-1", "ws-1"),
        new(p2, "user-1", "ws-2"),
        new(p4, "user-1", "ws-1"),
    };

    var first = new CodexProfileIndex(repeated, complete: true);
    CheckMatch(first.Find("user-1", "ws-1"), CodexProfileMatchKind.Unique, p1, "Repeated P1 stays Unique");
    CheckMatch(first.Find("user-1", "ws-2"), CodexProfileMatchKind.Unique, p2, "Sibling P2 stays Unique");

    var ambigForward = new CodexProfileIndex(withDuplicate, complete: true);
    var ambigReverse = new CodexProfileIndex(withDuplicate.Reverse(), complete: true);
    CheckMatch(ambigForward.Find("user-1", "ws-1"), CodexProfileMatchKind.Ambiguous, null, "Forward P1+P4 Ambiguous");
    CheckMatch(ambigReverse.Find("user-1", "ws-1"), CodexProfileMatchKind.Ambiguous, null, "Reverse P1+P4 Ambiguous");
    CheckMatch(ambigForward.Find("user-1", "ws-2"), CodexProfileMatchKind.Unique, p2, "Unrelated pair remains Unique");
    CheckMatch(ambigReverse.Find("user-1", "ws-2"), CodexProfileMatchKind.Unique, p2, "Unrelated pair reversed remains Unique");

    var recovered = new CodexProfileIndex(repeated.Reverse(), complete: true);
    CheckMatch(recovered.Find("user-1", "ws-1"), CodexProfileMatchKind.Unique, p1, "Recovered Unique(P1) after removing P4");
    Console.WriteLine("PASS repeat -> Ambiguous -> rebuild Unique recovery (forward and reversed)");
}

// 3. Conflicting pairs for one profile, empty GUID, or missing candidate IDs invalidate only that index.
{
    var invalidCases = new (string Name, CodexProfileCandidate[] Rows)[]
    {
        ("profile conflict (different workspace)", [new(p1, "user-1", "ws-1"), new(p1, "user-1", "ws-2"), new(p2, "user-2", "ws-2")]),
        ("profile conflict (different user)", [new(p1, "user-1", "ws-1"), new(p1, "user-2", "ws-1")]),
        ("empty profile guid", [new(Guid.Empty, "user-1", "ws-1"), new(p2, "user-2", "ws-2")]),
        ("null user", [new(p1, null, "ws-1"), new(p2, "user-2", "ws-2")]),
        ("empty user", [new(p1, "", "ws-1"), new(p2, "user-2", "ws-2")]),
        ("whitespace user", [new(p1, " \t ", "ws-1"), new(p2, "user-2", "ws-2")]),
        ("null account", [new(p1, "user-1", null), new(p2, "user-2", "ws-2")]),
        ("empty account", [new(p1, "user-1", ""), new(p2, "user-2", "ws-2")]),
        ("whitespace account", [new(p1, "user-1", "  "), new(p2, "user-2", "ws-2")]),
        ("case-only profile conflict", [new(p1, "User-1", "ws-1"), new(p1, "user-1", "ws-1")]),
        ("whitespace-only profile conflict", [new(p1, "user-1", "ws-1"), new(p1, "user-1 ", "ws-1")]),
    };

    foreach (var (name, rows) in invalidCases)
    {
        var invalidIndex = new CodexProfileIndex(rows, complete: true);
        CheckMatch(invalidIndex.Find("user-1", "ws-1"), CodexProfileMatchKind.Unknown, null, $"{name} -> pair 1 Unknown");
        CheckMatch(invalidIndex.Find("user-2", "ws-2"), CodexProfileMatchKind.Unknown, null, $"{name} -> pair 2 Unknown");
        CheckMatch(invalidIndex.Find("user-9", "ws-9"), CodexProfileMatchKind.Unknown, null, $"{name} -> absent pair Unknown");
    }

    var healthy = new CodexProfileIndex([new(p2, "user-2", "ws-2")], complete: true);
    CheckMatch(healthy.Find("user-2", "ws-2"), CodexProfileMatchKind.Unique, p2, "Independent healthy index unaffected");
    Console.WriteLine("PASS invalid/conflicting candidates invalidate whole index without affecting next index");
}

// 4. Incomplete input, empty complete input, throwing enumeration, single pass, and array mutation isolation.
{
    var incomplete = new CodexProfileIndex(new ThrowingEnumerable(), complete: false);
    CheckMatch(incomplete.Find("user-1", "ws-1"), CodexProfileMatchKind.Unknown, null, "Incomplete never reports Missing");
    CheckMatch(incomplete.Find(null, null), CodexProfileMatchKind.Unknown, null, "Incomplete null lookup Unknown");

    var emptyComplete = new CodexProfileIndex([], complete: true);
    CheckMatch(emptyComplete.Find("user-1", "ws-1"), CodexProfileMatchKind.Missing, null, "Empty complete index reports Missing");
    CheckMatch(emptyComplete.Find("", "ws-1"), CodexProfileMatchKind.Unknown, null, "Empty complete missing query reports Unknown");

    bool threwMidStream = false;
    try
    {
        _ = new CodexProfileIndex(ThrowAfterValid(new(p1, "user-1", "ws-1")), complete: true);
    }
    catch (InvalidOperationException)
    {
        threwMidStream = true;
    }
    Check(threwMidStream, "Enumeration exception after valid row must propagate");

    bool threwAfterInvalid = false;
    try
    {
        _ = new CodexProfileIndex(ThrowAfterValid(new(Guid.Empty, "user-1", "ws-1")), complete: true);
    }
    catch (InvalidOperationException)
    {
        threwAfterInvalid = true;
    }
    Check(threwAfterInvalid, "Enumeration exception after invalid row must propagate");

    var singlePass = new SinglePassEnumerable([new(p1, "user-1", "ws-1"), new(p2, "user-2", "ws-2")]);
    var fromSingle = new CodexProfileIndex(singlePass, complete: true);
    Check(singlePass.EnumerationCount == 1, $"Expected exactly 1 enumeration, got {singlePass.EnumerationCount}");
    CheckMatch(fromSingle.Find("user-1", "ws-1"), CodexProfileMatchKind.Unique, p1, "First lookup");
    CheckMatch(fromSingle.Find("user-2", "ws-2"), CodexProfileMatchKind.Unique, p2, "Second lookup");
    Check(singlePass.EnumerationCount == 1, "Lookups must not re-enumerate input");

    var buffer = new CodexProfileCandidate[] { new(p1, "user-1", "ws-1") };
    var snapshot = new CodexProfileIndex(buffer, complete: true);
    buffer[0] = new(p2, "user-2", "ws-2");
    Array.Clear(buffer);
    CheckMatch(snapshot.Find("user-1", "ws-1"), CodexProfileMatchKind.Unique, p1, "Mutated caller array does not affect snapshot");
    CheckMatch(snapshot.Find("user-2", "ws-2"), CodexProfileMatchKind.Missing, null, "Mutated entry does not appear in snapshot");
    Console.WriteLine("PASS incomplete/empty/exception/single-pass/array-mutation isolation");
}

// 5. Missing query args, case sensitivity, whitespace sensitivity, delimiter collisions, and safe ToString().
{
    var index = new CodexProfileIndex(
    [
        new(p1, "u:1", "w"),
        new(p2, "u", "1:w"),
        new(p3, "u\0a", "b"),
        new(p4, "u", "a\0b"),
    ], complete: true);

    CheckMatch(index.Find("u:1", "w"), CodexProfileMatchKind.Unique, p1, "Delimiter pair 1");
    CheckMatch(index.Find("u", "1:w"), CodexProfileMatchKind.Unique, p2, "Delimiter pair 2");
    CheckMatch(index.Find("u\0a", "b"), CodexProfileMatchKind.Unique, p3, "NUL pair 1");
    CheckMatch(index.Find("u", "a\0b"), CodexProfileMatchKind.Unique, p4, "NUL pair 2");
    CheckMatch(index.Find("U:1", "w"), CodexProfileMatchKind.Missing, null, "Case-sensitive user");
    CheckMatch(index.Find("u:1", "W"), CodexProfileMatchKind.Missing, null, "Case-sensitive account");
    CheckMatch(index.Find(" u:1", "w"), CodexProfileMatchKind.Missing, null, "Leading space not trimmed");
    CheckMatch(index.Find("u:1 ", "w"), CodexProfileMatchKind.Missing, null, "Trailing space not trimmed");
    CheckMatch(index.Find("u:1", "w "), CodexProfileMatchKind.Missing, null, "Trailing account space not trimmed");

    // Missing query arguments return Unknown only for that lookup.
    foreach (var (u, a) in new (string?, string?)[] { (null, "w"), ("", "w"), ("   ", "w"), ("u:1", null), ("u:1", ""), ("\t", "w"), ("u:1", "\r\n") })
        CheckMatch(index.Find(u, a), CodexProfileMatchKind.Unknown, null, "Missing query arg returns Unknown");
    CheckMatch(index.Find("u:1", "w"), CodexProfileMatchKind.Unique, p1, "Valid lookup unaffected by prior Unknown lookup");

    var candidate = new CodexProfileCandidate(p1, "secret-user", "secret-account");
    var match = index.Find("u:1", "w");
    Check(candidate.ToString() == nameof(CodexProfileCandidate), "CodexProfileCandidate.ToString must return type name only");
    Check(match.ToString() == nameof(CodexProfileMatch), "CodexProfileMatch.ToString must return type name only");
    Console.WriteLine("PASS strict ordinal matching, delimiter safety, query Unknown isolation, and ToString()");
}

static IEnumerable<CodexProfileCandidate> ThrowAfterValid(CodexProfileCandidate first)
{
    yield return first;
    throw new InvalidOperationException("Simulated stream failure");
}

sealed class ThrowingEnumerable : IEnumerable<CodexProfileCandidate>
{
    public IEnumerator<CodexProfileCandidate> GetEnumerator() =>
        throw new InvalidOperationException("Input must not be enumerated when complete=false");
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

sealed class SinglePassEnumerable(CodexProfileCandidate[] items) : IEnumerable<CodexProfileCandidate>
{
    public int EnumerationCount { get; private set; }

    public IEnumerator<CodexProfileCandidate> GetEnumerator()
    {
        EnumerationCount++;
        if (EnumerationCount > 1)
            throw new InvalidOperationException("Input was enumerated more than once");
        return ((IEnumerable<CodexProfileCandidate>)items).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
