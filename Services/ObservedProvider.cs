using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

// An observation source owns its persistence and delivers committed changes
// on the window dispatcher. A changed row must retain its identity.
internal interface IObservedProvider
{
    ProviderDescriptor Descriptor { get; }
    IReadOnlyList<ObservedAccount> Accounts { get; }
    Task StartAsync(Action<ObservedAccount> changed, CancellationToken token);
    Task StopAsync();
    Task<ObservedAccount> AddAsync(CancellationToken token);
    Task RemoveAsync(ObservedAccount account, CancellationToken token);
}

// No login material or transport payload in the UI projection. The adapter
// validates observations and publishes the limits it actually received.
internal sealed class ObservedAccount(ProviderDescriptor descriptor, string id, string name) : IRefreshableAccount
{
    internal ProviderDescriptor Descriptor { get; } = descriptor;
    public string id { get; } = id;
    internal IReadOnlyList<ProviderQuota> Quotas { get; set; } = [];
    public DateTime? last_updated { get; set; }
    public bool HasError { get; set; }
    public string LastErrorMessage { get; set; } = "";
    public bool IsRefreshing { get; set; }
    public bool IsRefreshQueued { get; set; }

    internal ProviderAccount Project(int index, bool anonymous) =>
        new(Descriptor.Id, id, anonymous ? $"Account {index + 1}" : name, HasError, last_updated, Quotas,
            Registration: Descriptor);
}
