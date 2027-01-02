#if WINDOWS_PROJECTS || MAC_PERSONAL
using AIUsageMonitor.Views;

namespace AIUsageMonitor.Services;

// Captured on the UI thread. Email can veto a stale profile association,
// but cannot identify the author of a conversation.
internal readonly record struct CodexRegistration(Guid LocalAccount, Guid Profile, string? Nickname, string Email)
{
    public override string ToString() => nameof(CodexRegistration);
}

// One read per profile and scan, never one per thread. Only opaque binding IDs
// leave the picker service. A match does not authorize a cross-home resume.
internal sealed class ExternalConversationProfiles
{
    internal readonly record struct Binding(Guid Thread, string Rollout, CodexProfileMatchKind Kind,
        Guid? Profile, Guid LocalAccount, string? Nickname, ExternalLogin Author,
        CodexHistoryVersion Version, long Modified, ExternalConversationSource Source, DateTimeOffset Updated)
    {
        public override string ToString() => nameof(Binding);
    }

    private readonly Dictionary<Guid, CodexRegistration> _byProfile = [];
    private readonly CodexProfileIndex _index;
    private readonly IReadOnlyDictionary<Binding, Guid>? _previous;
    internal Dictionary<Binding, Guid> Bindings { get; } = [];

    internal ExternalConversationProfiles(CodexRegistration[]? registrations,
        IReadOnlyDictionary<Binding, Guid>? previous, CancellationToken token)
    {
        _previous = previous;
        var candidates = new List<CodexProfileCandidate>();
        var accounts = new HashSet<Guid>();
        // Null is an incomplete inventory. Only a successful empty scan means
        // there really are no registered CLI profiles.
        bool complete = registrations != null;
        foreach (var entry in registrations ?? [])
        {
            token.ThrowIfCancellationRequested();
            if (entry.Profile == Guid.Empty || entry.LocalAccount == Guid.Empty ||
                string.IsNullOrWhiteSpace(entry.Email) || !accounts.Add(entry.LocalAccount) ||
                !_byProfile.TryAdd(entry.Profile, entry with { Nickname = ExternalConversationRow.SafeLabel(entry.Nickname) }) ||
                ExternalLogin.TryCodexProfile(entry.Profile, entry.Email) is not { } login)
            {
                complete = false;
                break;
            }
            candidates.Add(new(entry.Profile, login.User, login.Account));
        }
        _index = new(candidates, complete);
    }

    internal bool HasMatch(IndexedConversation thread) =>
        _index.Find(thread.CreatorUser, thread.CreatorAccount).Kind == CodexProfileMatchKind.Unique;

    internal string Email(Guid profile) => _byProfile[profile].Email;

    internal ExternalConversationRow Attach(IndexedConversation thread, ExternalConversationRow row,
        CodexHistoryVersion version, bool checkLease)
    {
        var match = _index.Find(thread.CreatorUser, thread.CreatorAccount);
        var registration = match.ProfileId is Guid id ? _byProfile[id] : default;
        var nickname = registration.Nickname;
        long modified = 0;
        bool available = false;
        if (row.AccountMismatch && match.ProfileId.HasValue && thread.Paginated && version.Bytes > 0)
        {
            var file = new FileInfo(thread.Rollout!);
            if (file.Exists && file.Length == version.Bytes)
            {
                modified = file.LastWriteTimeUtc.Ticks;
                available = true;
            }
        }
        var key = new Binding(thread.Id, thread.Rollout!, match.Kind, match.ProfileId,
            registration.LocalAccount, nickname, new(thread.CreatorAccount!, thread.CreatorUser), version, modified,
            row.Key.Source, thread.UpdatedAt);
        var binding = _previous != null && _previous.TryGetValue(key, out var existing)
            ? existing : Guid.NewGuid();
        Bindings.Add(key, binding);

        return row with
        {
            BindingId = binding,
            ContextAvailable = available,
            IsBusy = row.IsBusy || available && checkLease && TerminalSessions.IsBusy(registration.Profile),
            RegisteredNickname = nickname,
            MatchState = match.Kind switch
            {
                CodexProfileMatchKind.Unique => CodexMatchState.Matched,
                _ when !row.AccountMismatch => null, // Original CLI login suffices.
                CodexProfileMatchKind.Missing => CodexMatchState.NeedsConnection,
                _ => CodexMatchState.Unknown
            }
        };
    }
}
#endif
