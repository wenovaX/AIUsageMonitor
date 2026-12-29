using System.Diagnostics;

namespace AIUsageMonitor.Services;

public static class AppDataPaths
{
#if MACCATALYST && MAC_PERSONAL
    public static string UserDataDirectory => StorageManager.UserDataDirectory;
    public static string DataDirectory { get; } = Path.Combine(UserDataDirectory, "data");
#elif MACCATALYST
    public static string UserDataDirectory { get; } = EnsureDirectory(Path.Combine(StorageRoot,
        DocumentationPreview.Enabled ? "documentation-preview-data" : "userdata"));
    public static string DataDirectory { get; } = EnsureDirectory(Path.Combine(UserDataDirectory, "data"));
    private static string StorageRoot => StorageLocation.DefaultMacParent;
#else
    // Resolve the instance key without touching storage. Only the owner may initialize it.
    public static string UserDataDirectory { get; } = Path.Combine(GetExecutableDirectory(),
        DocumentationPreview.Enabled ? "documentation-preview-data" : "userdata");
    public static string DataDirectory { get; } = Path.Combine(UserDataDirectory, "data");

    internal static void PrepareStorage()
    {
        Directory.CreateDirectory(DataDirectory);
        // Never start a second, empty store if the portable store is inaccessible.
        using var probe = new FileStream(Path.Combine(DataDirectory, Path.GetRandomFileName()),
            FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
    }
#endif

    public static string GetDataFilePath(string fileName, string? legacyDirectory = null)
    {
        var path = Path.Combine(DataDirectory, fileName);
        // Screenshot builds must never discover or migrate the user's actual accounts or settings.
        if (DocumentationPreview.Enabled)
            return path;

#if !MACCATALYST
        foreach (var sourceDirectory in GetLegacyDataDirectories(legacyDirectory))
        {
            if (File.Exists(path))
                break;

            var sourcePath = Path.Combine(sourceDirectory, fileName);
            if (File.Exists(sourcePath) && !PathsEqual(sourcePath, path))
            {
                // A failed copy must not shadow the original on the next launch.
                CopyLegacyFile(sourcePath, path);
                TryDeleteFile(sourcePath);
                Debug.WriteLine($"[Migration] Moved legacy data file to userdata: {fileName}");
            }
        }

#endif
        return path;
    }

#if !MACCATALYST
    private static void CopyLegacyFile(string source, string destination)
    {
        string staging = Path.Combine(DataDirectory, Path.GetRandomFileName());
        using var input = File.OpenRead(source);
        var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output) input.CopyTo(output);
            File.Move(staging, destination, overwrite: false);
        }
        catch
        {
            TryDeleteFile(staging);
            throw;
        }
    }
#endif

    private static string GetExecutableDirectory()
    {
        var candidates = new[]
        {
            TryGetMainModulePath(),
            Environment.GetCommandLineArgs().FirstOrDefault(),
            Environment.ProcessPath,
            AppContext.BaseDirectory
        };

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            var fullPath = Path.GetFullPath(candidate);
            var directory = Directory.Exists(fullPath)
                ? fullPath
                : Path.GetDirectoryName(fullPath);

            if (!string.IsNullOrWhiteSpace(directory) &&
                !directory.Contains(Path.Combine("Temp", ".net"), StringComparison.OrdinalIgnoreCase))
            {
                return directory;
            }
        }

        return AppContext.BaseDirectory;
    }

    private static string? TryGetMainModulePath()
    {
        try
        {
            return Process.GetCurrentProcess().MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> GetLegacyDataDirectories(string? legacyDirectory)
    {
        if (!string.IsNullOrWhiteSpace(legacyDirectory))
            yield return legacyDirectory;

        var extractedDataDirectory = Path.Combine(AppContext.BaseDirectory, "userdata", "data");
        if (!PathsEqual(extractedDataDirectory, DataDirectory))
            yield return extractedDataDirectory;

        var tempNetDirectory = Path.Combine(Path.GetTempPath(), ".net", "AIUsageMonitor");
        if (!Directory.Exists(tempNetDirectory))
            yield break;

        foreach (var dataDirectory in EnumerateDataDirectories(tempNetDirectory))
        {
            if (!PathsEqual(dataDirectory, DataDirectory))
                yield return dataDirectory;
        }
    }

    private static IEnumerable<string> EnumerateDataDirectories(string root)
    {
        try
        {
            return Directory.EnumerateDirectories(root, "data", SearchOption.AllDirectories).ToList();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Migration] Failed to scan extracted userdata directories ({ex.GetType().Name})");
            return Array.Empty<string>();
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Migration] Failed to delete legacy data file ({ex.GetType().Name})");
        }
    }

#if MACCATALYST && !MAC_PERSONAL
    private static string EnsureDirectory(string path)
    {
        if (new DirectoryInfo(StorageRoot).LinkTarget is not null || new DirectoryInfo(path).LinkTarget is not null)
            throw new IOException("Unexpected symbolic link in app storage.");
        Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

#endif

    private static bool PathsEqual(string left, string right)
    {
        return string.Equals(
            Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
    }
}
