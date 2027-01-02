namespace AIUsageMonitor.Services;

// Callers resolve links or reject redirected paths before checking boundaries.
// A project must neither contain the account store nor be contained by it.
internal static class ProjectFolderPolicy
{
    internal static bool Allows(string path, bool managed, string workspaceRoot, params string[] protectedRoots)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(workspaceRoot) ||
            protectedRoots.Length == 0) return false;
        path = Canonical(path);
        workspaceRoot = Canonical(workspaceRoot);
        if (Contains(path, workspaceRoot) || managed != Contains(workspaceRoot, path)) return false;
        return Outside(path, protectedRoots);
    }

    internal static bool Outside(string path, params string[] protectedRoots)
    {
        if (!Path.IsPathFullyQualified(path) || protectedRoots.Length == 0) return false;
        path = Canonical(path);
        foreach (var root in protectedRoots)
        {
            if (!Path.IsPathFullyQualified(root)) return false;
            var protectedPath = Canonical(root);
            if (Contains(path, protectedPath) || Contains(protectedPath, path)) return false;
        }
        return true;
    }

    private static string Canonical(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).Normalize();

    private static bool Contains(string root, string path) =>
        path.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
        (path.Length == root.Length || Path.EndsInDirectorySeparator(root) ||
            path[root.Length] == Path.DirectorySeparatorChar);
}
