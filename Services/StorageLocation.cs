namespace AIUsageMonitor.Services;

internal enum StorageMode { Default, Portable, Custom }

// Modes describe where userdata belongs. Only a custom location pins an absolute
// path. A portable installation follows the application when moved as a unit.
internal sealed record StorageLocation(
    [property: System.Text.Json.Serialization.JsonRequired] StorageMode Mode, string? Parent = null)
{
#if MACCATALYST
    internal static string DefaultMacParent => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "AIUsageMonitor");
#endif

    // Long-lived services cache absolute paths. Check the live directories again
    // before destructive operations and on return from asynchronous login or I/O.
    internal static void RequireActiveStore()
    {
#if MACCATALYST && MAC_PERSONAL
        StorageManager.Session.RequireAvailable();
#endif
    }

    internal string Resolve(string defaultParent, string portableParent)
    {
        var parent = Mode switch
        {
            StorageMode.Default when Parent == null => defaultParent,
            StorageMode.Portable when Parent == null => portableParent,
            StorageMode.Custom when Parent != null => Parent,
            _ => throw new InvalidDataException("Invalid storage selection.")
        };
        if (!Path.IsPathFullyQualified(parent) || parent.Contains('\0'))
            throw new InvalidDataException("An absolute directory is required.");
        return Path.Combine(Path.GetFullPath(parent), "userdata");
    }
}
