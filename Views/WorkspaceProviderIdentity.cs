using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal sealed record WorkspaceProviderIdentity(string Mark, string AccentKey, Color ShortArc, Color LongArc, Color DrawerTint)
{
    internal static WorkspaceProviderIdentity For(ProviderDescriptor item) =>
        new(item.Mark, item.AccentKey, AppPalette.Get(item.AccentKey),
            AppPalette.Get(item.SecondaryKey), AppPalette.Get(item.DrawerKey));
}
