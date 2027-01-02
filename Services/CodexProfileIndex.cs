#if WINDOWS_PROJECTS || MAC_PERSONAL
namespace AIUsageMonitor.Services;

internal readonly record struct CodexProfileCandidate(Guid ProfileId, string? UserId, string? AccountId)
{
    public override string ToString() => nameof(CodexProfileCandidate);
}

internal enum CodexProfileMatchKind { Unknown = 0, Missing, Unique, Ambiguous }

internal readonly record struct CodexProfileMatch(CodexProfileMatchKind Kind, Guid? ProfileId)
{
    public override string ToString() => nameof(CodexProfileMatch);
}

internal sealed class CodexProfileIndex
{
    private readonly record struct IdentityPair(string UserId, string AccountId);

    private sealed class OrdinalPairComparer : IEqualityComparer<IdentityPair>
    {
        internal static readonly OrdinalPairComparer Instance = new();

        public bool Equals(IdentityPair x, IdentityPair y) =>
            string.Equals(x.UserId, y.UserId, StringComparison.Ordinal) &&
            string.Equals(x.AccountId, y.AccountId, StringComparison.Ordinal);

        public int GetHashCode(IdentityPair obj) =>
            HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(obj.UserId),
                StringComparer.Ordinal.GetHashCode(obj.AccountId));
    }

    private readonly Dictionary<IdentityPair, CodexProfileMatch>? _matches;

    internal CodexProfileIndex(IEnumerable<CodexProfileCandidate> candidates, bool complete)
    {
        if (!complete)
            return;

        ArgumentNullException.ThrowIfNull(candidates);

        var byProfile = new Dictionary<Guid, IdentityPair>();
        var byPair = new Dictionary<IdentityPair, CodexProfileMatch>(OrdinalPairComparer.Instance);
        bool invalid = false;

        foreach (var candidate in candidates)
        {
            if (invalid)
                continue;

            if (candidate.ProfileId == Guid.Empty ||
                string.IsNullOrWhiteSpace(candidate.UserId) ||
                string.IsNullOrWhiteSpace(candidate.AccountId))
            {
                invalid = true;
                continue;
            }

            var pair = new IdentityPair(candidate.UserId, candidate.AccountId);
            if (byProfile.TryGetValue(candidate.ProfileId, out var existingPair))
            {
                if (!OrdinalPairComparer.Instance.Equals(existingPair, pair))
                    invalid = true;
                continue;
            }

            byProfile.Add(candidate.ProfileId, pair);
            if (!byPair.TryGetValue(pair, out var existingMatch))
            {
                byPair.Add(pair, new(CodexProfileMatchKind.Unique, candidate.ProfileId));
            }
            else if (existingMatch.Kind == CodexProfileMatchKind.Unique)
            {
                byPair[pair] = new(CodexProfileMatchKind.Ambiguous, null);
            }
        }

        _matches = invalid ? null : byPair;
    }

    internal CodexProfileMatch Find(string? creatorUserId, string? creatorAccountId)
    {
        if (_matches is null ||
            string.IsNullOrWhiteSpace(creatorUserId) ||
            string.IsNullOrWhiteSpace(creatorAccountId))
        {
            return new(CodexProfileMatchKind.Unknown, null);
        }

        return _matches.TryGetValue(new IdentityPair(creatorUserId, creatorAccountId), out var match)
            ? match
            : new(CodexProfileMatchKind.Missing, null);
    }
}
#endif
