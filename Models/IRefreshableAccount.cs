namespace AIUsageMonitor.Models;

internal interface IRefreshableAccount
{
    string id { get; }
    DateTime? last_updated { get; }
    bool IsRefreshing { get; set; }
    bool IsRefreshQueued { get; set; }
    bool HasError { get; set; }
    bool HasCredentialConflict => false;
    string LastErrorMessage { set; }
}
