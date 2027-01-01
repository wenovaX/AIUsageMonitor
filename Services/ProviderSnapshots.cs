using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

// UI-thread snapshots are shared by the menu, workspace and reset scheduler.
// Copy the reference array only on a change: readers can be enumerating it
// when enqueuing a refresh synchronously publishes a new phase.
internal sealed class ProviderSnapshots
{
    private readonly Dictionary<IRefreshableAccount, int> _indices = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<int> _dirty = [];
    private ProviderAccount[]? _accounts;
    private bool _anonymous;
    private string? _language;

    internal void Clear()
    {
        _accounts = null;
        _dirty.Clear();
        _indices.Clear();
    }

    internal void Invalidate(IRefreshableAccount source)
    {
        if (_indices.TryGetValue(source, out int index))
            _dirty.Add(index);
    }

    internal IReadOnlyList<ProviderAccount> Read(AccountDirectory directory, bool anonymous, DateTimeOffset? at = null)
    {
        var now = at ?? DateTimeOffset.UtcNow;
        int count = directory.Count;
        var language = LocalizationManager.ActiveLanguage;
        ProviderAccount[] Rebuild()
        {
            Clear();
            _anonymous = anonymous;
            _language = language;
            var initial = new ProviderAccount[count];
            for (int i = 0; i < count; i++)
            {
                var source = directory[i];
                _indices.Add(source, i);
                initial[i] = directory.Project(i, anonymous, now);
            }
            return _accounts = initial;
        }

        if (_accounts == null || _accounts.Length != count || _anonymous != anonymous || _language != language)
            return Rebuild();

        ProviderAccount[]? next = null;
        foreach (var (source, index) in _indices)
        {
            // A remove/add or reorder can preserve the total number of accounts.
            if (!ReferenceEquals(source, directory[index]))
                return Rebuild();
            var current = _accounts[index];
            if (current.CacheExpiresAt > now && !_dirty.Contains(index) &&
                current.LastUpdated == source.last_updated && current.HasError == source.HasError &&
                (source is not CodexAccount codex || current.SubscriptionUntil == codex.SubscriptionUntil) &&
                (source is not CloudAccount cloud || current.HasGoogleLogin == cloud.HasGoogleLogin &&
                    current.AgyLinked == cloud.AgyLinked && current.AgyNeedsRelink == cloud.AgyNeedsRelink))
            {
                if (current.IsRefreshing == source.IsRefreshing && current.IsRefreshQueued == source.IsRefreshQueued)
                    continue;
                current = current with { IsRefreshing = source.IsRefreshing, IsRefreshQueued = source.IsRefreshQueued };
            }
            else current = directory.Project(index, anonymous, now);
            (next ??= (ProviderAccount[])_accounts.Clone())[index] = current;
        }
        _dirty.Clear();
        return _accounts = next ?? _accounts;
    }
}
