using Foundation;
using ServiceManagement;

namespace AIUsageMonitor.Services;

// SMAppService.h supports Mac Catalyst 16+. The .NET binding only lists macOS 13.
// Each entry point checks the Catalyst version before accessing ServiceManagement.
#pragma warning disable CA1416
internal static class MacLoginItem
{
    internal enum State { Unsupported, Off, Enabled, ApprovalRequired, NotFound }

    // System Settings can change this while the app is running. Do not cache it in userdata.
    internal static State Current => !OperatingSystem.IsMacCatalystVersionAtLeast(16)
        ? State.Unsupported
        : SMAppService.MainApp.Status switch
        {
            SMAppServiceStatus.Enabled => State.Enabled,
            SMAppServiceStatus.RequiresApproval => State.ApprovalRequired,
            SMAppServiceStatus.NotRegistered => State.Off,
            _ => State.NotFound
        };

    private static readonly SemaphoreSlim Changes = new(1, 1);

    internal static async Task SetEnabledAsync(bool enabled)
    {
        if (!OperatingSystem.IsMacCatalystVersionAtLeast(16)) return;
        await Changes.WaitAsync();
        try { await ChangeRegistrationAsync(enabled); }
        finally { Changes.Release(); }
    }

    private static async Task ChangeRegistrationAsync(bool enabled)
    {
        var previous = await Task.Run(() => Current);
        if (enabled && previous == State.Enabled ||
            !enabled && previous is State.Off or State.NotFound) return;

        if (enabled && previous == State.ApprovalRequired)
        {
            SMAppService.OpenSystemSettingsLoginItems();
            return;
        }

        // Opening System Settings above stays on the UI thread. Registration
        // and its status check both wait for replies from the service daemon.
        await Task.Run(() =>
        {
            NSError? error;
            bool ok = enabled ? SMAppService.MainApp.Register(out error) : SMAppService.MainApp.Unregister(out error);
            if (!ok && !(enabled && Current == State.ApprovalRequired))
                throw new InvalidOperationException(error?.LocalizedDescription);
        });
    }

    internal static void OpenSettings()
    {
        if (OperatingSystem.IsMacCatalystVersionAtLeast(16))
            SMAppService.OpenSystemSettingsLoginItems();
    }
}
#pragma warning restore CA1416
