#if MAC_PERSONAL || WINDOWS_PROJECTS
namespace AIUsageMonitor.Services;

// User-created files live outside authentication, settings, migration and reset boundaries.
internal static class AgentWorkspace
{
    internal static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "AIUsageMonitor Workspaces");

    internal static string Prepare(string root, ProjectOwner owner, Guid? project)
    {
        if (!Path.IsPathFullyQualified(root) || owner.AccountId == Guid.Empty || project == Guid.Empty ||
            owner.Provider is not (AiProvider.Codex or AiProvider.Antigravity or AiProvider.GeminiApi or AiProvider.OpenAiApi)) throw new InvalidDataException();
        var group = PrivateDirectory(root);
        var account = PrivateDirectory(Path.Combine(group, $"{owner.Provider}-{owner.AccountId:N}"));
        return PrivateDirectory(Path.Combine(account, project?.ToString("N") ?? $"Quick-{Guid.NewGuid():N}"));
    }

    private static string PrivateDirectory(string path)
    {
        if (new DirectoryInfo(path).LinkTarget != null) throw new IOException();
        var dir = OperatingSystem.IsWindows() ? Directory.CreateDirectory(path) :
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (dir.LinkTarget != null) throw new IOException();
        return dir.FullName;
    }

    internal static void DropEmptyQuickFolder(string directory)
    {
        // Never recurse. Preserve even a single generated or hidden file.
        try
        {
            if (new DirectoryInfo(directory).LinkTarget == null) Directory.Delete(directory, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
#endif
