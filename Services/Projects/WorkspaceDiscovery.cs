#if MAC_PERSONAL || WINDOWS_PROJECTS
using System.Text.Json;

namespace AIUsageMonitor.Services;

[Flags]
internal enum WorkspaceSources { All = 0, Codex = 1, Antigravity = 2 }

internal sealed record WorkspaceIndexLocation(string File, WorkspaceIndexKind Kind, string Home)
{
    internal string DatabaseHome => Path.GetDirectoryName(File)!;
}

internal sealed record WorkspaceFolder(string Path, WorkspaceSources Sources, DateTimeOffset? UpdatedAt)
{
    internal string Name => System.IO.Path.GetFileName(Path);
    internal bool Matches(WorkspaceSources filter, string query) =>
        (filter == WorkspaceSources.All || (Sources & filter) != 0) &&
        Path.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);
}

// Only inspect known indexes. An entry is a suggestion, never a login, session
// or permission to start a terminal. The editor validates the folder again on save.
internal sealed class WorkspaceDiscovery(string home, string? codexHome, string? sqliteHome,
    string? agyHome, string? agyCliHome)
{
    internal static WorkspaceDiscovery ForUser() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetEnvironmentVariable("CODEX_HOME"), Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME"),
        Environment.GetEnvironmentVariable("AGY_HOME"), Environment.GetEnvironmentVariable("AGY_CLI_HOME"));

    internal static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    // Both pickers must resolve the same installation, including separate Codex state roots.
    internal WorkspaceIndexLocation[] Indexes(CancellationToken token, out string[] protectedRoots)
    {
        token.ThrowIfCancellationRequested();
        protectedRoots = [];
        if (!WorkspaceIndexReader.LocalPath(home)) return [];
        string gemini = Path.Combine(home, ".gemini"), codex = Path.Combine(home, ".codex");
        var excluded = new List<string> { gemini, codex };
        var indexes = new List<WorkspaceIndexLocation>();
        void AddIndex(string? setting, string fallback, WorkspaceIndexKind kind)
        {
            try
            {
                string folder = string.IsNullOrWhiteSpace(setting) ? fallback : setting;
                bool exists = LocalDirectory(folder);
                if (exists) excluded.Add(folder);
                if (kind == WorkspaceIndexKind.Codex)
                {
                    var profile = folder;
                    string? location = (exists ? ConfiguredDatabaseHome(folder) : null) ?? sqliteHome;
                    if (!string.IsNullOrWhiteSpace(location))
                    {
                        if (!LocalDirectory(location)) return;
                        folder = location;
                        excluded.Add(folder);
                    }
                    else if (!exists) return;
                    if (StateDatabase(folder, token) is { } file) indexes.Add(new(file, kind, profile));
                }
                else if (exists) indexes.Add(new(Path.Combine(folder, "conversation_summaries.db"), kind, home));
            }
            catch (Exception ex) when (Unavailable(ex)) { /* Keep the other sources available. */ }
        }

        AddIndex(codexHome, codex, WorkspaceIndexKind.Codex);
        AddIndex(agyHome, Path.Combine(gemini, "antigravity"), WorkspaceIndexKind.AntigravityApp);
        AddIndex(agyCliHome, Path.Combine(gemini, "antigravity-cli"), WorkspaceIndexKind.AntigravityCli);
        protectedRoots = excluded.ToArray();
        return indexes.ToArray();
    }

    internal WorkspaceFolder[] Find(IEnumerable<string?> registered, Func<string, bool> allowed, CancellationToken token)
    {
        var indexes = Indexes(token, out var protectedRoots);
        var skip = new HashSet<string>(Paths);
        foreach (var root in registered)
            if (root != null) skip.Add(Path.TrimEndingDirectorySeparator(root));
        var folders = new Dictionary<string, WorkspaceFolder>(Paths);
        foreach (var (file, kind, _) in indexes)
        {
            var source = kind == WorkspaceIndexKind.Codex ? WorkspaceSources.Codex : WorkspaceSources.Antigravity;
            foreach (var row in WorkspaceIndexReader.Read(file, kind, token))
            {
                token.ThrowIfCancellationRequested();
                var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(row.Path));
                if (skip.Contains(path)) continue;
                if (folders.TryGetValue(path, out var old))
                {
                    var latest = old.UpdatedAt is null || row.UpdatedAt > old.UpdatedAt ? row.UpdatedAt : old.UpdatedAt;
                    if (latest != old.UpdatedAt || (old.Sources & source) == 0)
                        folders[path] = old with { UpdatedAt = latest, Sources = old.Sources | source };
                    continue;
                }
                try
                {
                    if (ProjectFolderPolicy.Outside(path, protectedRoots) &&
                        LocalDirectory(path) && allowed(path))
                    {
                        folders.Add(path, new(path, source, row.UpdatedAt));
                        continue;
                    }
                }
                catch (Exception ex) when (Unavailable(ex)) { }
                skip.Add(path);
            }
        }
        token.ThrowIfCancellationRequested();
        return folders.Values.OrderByDescending(f => f.UpdatedAt).ThenBy(f => f.Path, Paths).ToArray();
    }

    private static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or InvalidDataException or JsonException;

    internal static bool LocalDirectory(string path)
    {
        if (!WorkspaceIndexReader.LocalPath(path)) return false;
        var directory = new DirectoryInfo(path);
        if (directory.Parent == null || OperatingSystem.IsWindows() &&
            new DriveInfo(directory.Root.FullName).DriveType is not (DriveType.Fixed or DriveType.Removable)) return false;
        var parts = new Stack<DirectoryInfo>();
        for (var current = directory; current.Parent != null; current = current.Parent) parts.Push(current);
        foreach (var part in parts)
            if (!part.Exists || (part.Attributes & FileAttributes.ReparsePoint) != 0 || part.LinkTarget != null) return false;
        return true;
    }

    // Only a top-level literal is supported. Never execute a config, follow
    // includes or inspect provider credentials in order to locate the index.
    private static string? ConfiguredDatabaseHome(string folder)
    {
        var file = new FileInfo(Path.Combine(folder, "config.toml"));
        if (!file.Exists || file.Length > 1024 * 1024 || file.LinkTarget != null ||
            file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
        using var reader = file.OpenText();
        while (reader.ReadLine() is { } line)
        {
            var text = line.TrimStart();
            if (text.StartsWith('[')) break;
            int eq = text.IndexOf('=');
            if (eq <= 0 || text[..eq].TrimEnd() != "sqlite_home") continue;
            string value = text[(eq + 1)..].TrimStart();
            if (value.Length < 2 || value[0] is not ('\'' or '"')) break;
            for (int i = 1; i < value.Length; i++)
            {
                if (value[0] == '"' && value[i] == '\\') { i++; continue; }
                if (value[i] != value[0]) continue;
                var tail = value[(i + 1)..].TrimStart();
                if (tail.Length != 0 && !tail.StartsWith('#')) return null;
                if (value[0] == '\'') return value[1..i];
                using var json = JsonDocument.Parse(value[..(i + 1)]);
                return json.RootElement.GetString();
            }
            break;
        }
        return null;
    }

    internal static string? StateDatabase(string folder, CancellationToken token)
    {
        int newest = -1;
        string? path = null;
        foreach (var file in Directory.EnumerateFiles(folder, "state*.sqlite"))
        {
            token.ThrowIfCancellationRequested();
            var name = Path.GetFileNameWithoutExtension(file);
            if (name == "state" && newest < 0) path = file;
            if (!name.StartsWith("state_", StringComparison.Ordinal) ||
                !int.TryParse(name.AsSpan(6), out int version) || version <= newest) continue;
            newest = version;
            path = file;
        }
        return path;
    }
}
#endif
