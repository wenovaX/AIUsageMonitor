using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace AIUsageMonitor.Services;

internal enum ProjectOrigin { Manual, Imported }

internal sealed record Project(Guid Id, string Name, string? RootPath, ImmutableArray<string> AdditionalFolders,
    bool IsFavorite, ProjectOrigin Origin, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public string? Description { get; set; }
    public int Badge { get; set; }
}

internal readonly record struct ProjectOwner(
    [property: JsonRequired] AiProvider Provider, [property: JsonRequired] Guid AccountId)
{
    internal static ProjectOwner? ForAccount(AiProvider provider, string? id)
    {
#if WINDOWS_PROJECTS
        if (provider is AiProvider.GeminiApi or AiProvider.OpenAiApi && Guid.TryParseExact(id, "N", out var project) && project != Guid.Empty)
            return new(provider, project);
#endif
        if (provider is not (AiProvider.Codex or AiProvider.Antigravity) || string.IsNullOrWhiteSpace(id))
            return null;
        if (Guid.TryParse(id, out var guid))
            return guid == Guid.Empty ? null : new(provider, guid);
        if (provider != AiProvider.Codex) return null;

        // A legacy Codex ID is a case-insensitive account key. Only the project
        // catalog and workspace path get this stable UUID, never the login store.
        var key = "AIUsageMonitor/ProjectOwner/Codex/" + id.ToUpperInvariant();
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x80); // Custom UUIDv8
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return new(provider, new Guid(bytes.AsSpan(0, 16), bigEndian: true));
    }
}

// A null override follows the common folders. An empty override explicitly grants only the root.
internal sealed record ProjectAccountHistory(Guid ProjectId, ProjectOwner Owner, DateTimeOffset? LastLaunchedAt,
    int RecentOrder, long LaunchCount, ImmutableArray<string>? FolderOverride);

internal sealed record ProjectDocument(int Version, Project[] Projects, ProjectAccountHistory[] History)
{
    // Catalogs created before migration have no receipts.
    public ProjectOwner[] MigratedOwners { get; set; } = [];
}

// A detached snapshot. No filesystem access here: offline volumes must survive a load/save cycle.
internal sealed class ProjectCatalog
{
    internal const int MaxFolders = 8;
    internal const int MaxRecent = 8;
    private const int Version = 2;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly HashSet<ProjectOwner> _migrated = [];
    private readonly Dictionary<Guid, Project> _projects = [];
    private readonly Dictionary<(ProjectOwner Owner, Guid Id), ProjectAccountHistory> _history = [];

    internal IReadOnlyCollection<Project> Projects => _projects.Values;
    internal Project Get(Guid id) => _projects[id];

    internal ProjectCatalog() { }

    internal ProjectCatalog(ProjectDocument document)
    {
        if (document.Version is not (1 or Version) || document.Projects == null || document.History == null || document.MigratedOwners == null)
            throw new InvalidDataException("Unsupported project catalog.");

        foreach (var owner in document.MigratedOwners)
        {
            CheckOwner(owner);
            if (!_migrated.Add(owner)) throw new InvalidDataException("Duplicate project migration receipt.");
        }

        foreach (var project in document.Projects)
        {
            Validate(project);
            if ((document.Version == 1 && project.RootPath == null) || !_projects.TryAdd(project.Id, project))
                throw new InvalidDataException("Duplicate project.");
        }

        foreach (var entry in document.History)
        {
            if (entry == null || !_projects.TryGetValue(entry.ProjectId, out var project) ||
                entry.RecentOrder < 0 || entry.LaunchCount < 0 || entry.LastLaunchedAt == default(DateTimeOffset) ||
                (entry.LaunchCount > 0 && entry.LastLaunchedAt == null) ||
                !_history.TryAdd((entry.Owner, entry.ProjectId), entry))
                throw new InvalidDataException("Invalid project history.");
            CheckOwner(entry.Owner);
            if (entry.FolderOverride is { } folders) ValidateFolders(project.RootPath, folders);
        }
    }

    internal ProjectDocument Snapshot() => new(Version, [.. _projects.Values], [.. _history.Values])
        { MigratedOwners = [.. _migrated] };

    internal bool Migrated(ProjectOwner owner) => _migrated.Contains(owner);

    // Validate the entire profile before merging it. Order is newest first, with no
    // launch timestamp or count in the legacy format. The first duplicate wins.
    internal bool Import(ProjectOwner owner, string[][] rows)
    {
        CheckOwner(owner);
        if (Migrated(owner)) return false;
        if (rows.Length > MaxRecent) throw new InvalidDataException("Too many recent projects.");
        var entries = new List<(string Root, ImmutableArray<string> Folders)>();
        foreach (var row in rows)
        {
            if (row is not { Length: > 0 and <= MaxFolders }) throw new InvalidDataException("Invalid project.");
            var root = Normalize(row[0]);
            var folders = NormalizeFolders([.. row.AsSpan(1)]);
            ValidateFolders(root, folders);
            entries.Add((root, folders));
        }
        for (int i = 0; i < entries.Count; i++)
        {
            var (root, folders) = entries[i];
            var project = FindOrAddRecent(root);
            _history.TryAdd((owner, project.Id), new(project.Id, owner, null, i, 0, folders));
        }
        return _migrated.Add(owner);
    }

    // Only old picker data identifies projects by folder. Never merge a named profile by path.
    private Project FindOrAddRecent(string root)
    {
        var name = Path.GetFileName(root);
        return Projects.FirstOrDefault(p => p.Origin == ProjectOrigin.Imported && Paths.Equals(p.RootPath, root))
            ?? Add(string.IsNullOrWhiteSpace(name) ? root : name, root, [], ProjectOrigin.Imported);
    }

    internal ProjectAccountHistory? HistoryFor(Guid id, ProjectOwner owner) => _history.GetValueOrDefault((owner, id));

    // Index each launch once, retaining the first entry on ties (including legacy dates).
    internal (Project Item, ProjectAccountHistory? Last)[] OrderedRows()
    {
        var latest = new Dictionary<Guid, ProjectAccountHistory>();
        foreach (var row in _history.Values)
            if (!latest.TryGetValue(row.ProjectId, out var old) ||
                Nullable.Compare(row.LastLaunchedAt, old.LastLaunchedAt) > 0)
                latest[row.ProjectId] = row;
        return Projects.Select(p => (Item: p, Last: latest.GetValueOrDefault(p.Id)))
            .OrderByDescending(r => r.Item.IsFavorite).ThenByDescending(r => r.Last?.LastLaunchedAt)
            .ThenByDescending(r => r.Item.UpdatedAt).ToArray();
    }

    internal Project Add(string name, string? root, ImmutableArray<string> additionalFolders,
        ProjectOrigin origin = ProjectOrigin.Manual, string? description = null, int badge = 0)
    {
        var now = DateTimeOffset.UtcNow;
        var item = new Project(Guid.NewGuid(), CleanName(name), root == null ? null : Normalize(root),
            NormalizeFolders(additionalFolders), false, origin, now, now) { Description = description, Badge = badge };
        Validate(item);
        _projects.Add(item.Id, item);
        return item;
    }

    internal Project Edit(Guid id, string name, string? root, ImmutableArray<string> additionalFolders, bool favorite,
        string? description = null, int badge = 0)
    {
        var previous = Get(id);
        var item = previous with
        {
            Name = CleanName(name), RootPath = root == null ? null : Normalize(root),
            AdditionalFolders = NormalizeFolders(additionalFolders), IsFavorite = favorite,
            Description = description, Badge = badge, UpdatedAt = DateTimeOffset.UtcNow,
            Origin = ProjectOrigin.Manual
        };
        Validate(item);
        if (!Paths.Equals(previous.RootPath, item.RootPath))
        {
            // Old private grants belong to the old root. Never carry them into a new workspace.
            foreach (var pair in _history.Where(p => p.Key.Id == id && p.Value.FolderOverride != null).ToArray())
                _history[pair.Key] = pair.Value with { FolderOverride = null };
        }
        return _projects[id] = item;
    }

    internal void Favorite(Guid id, bool favorite) =>
        _projects[id] = Get(id) with { IsFavorite = favorite, UpdatedAt = DateTimeOffset.UtcNow };

    internal void Remove(Guid id)
    {
        if (!_projects.ContainsKey(id)) return;
        _projects.Remove(id);
        foreach (var key in _history.Keys.Where(k => k.Id == id).ToArray()) _history.Remove(key);
    }

    internal IEnumerable<ProjectAccountHistory> Recent(ProjectOwner owner)
    {
        CheckOwner(owner);
        return _history.Values.Where(row => row.Owner == owner)
            .OrderByDescending(row => row.LastLaunchedAt).ThenBy(row => row.RecentOrder).Take(MaxRecent);
    }

    internal ImmutableArray<string> FoldersFor(Guid id, ProjectOwner owner)
    {
        CheckOwner(owner);
        var item = Get(id);
        if (item.RootPath == null) return [];
        var extras = _history.GetValueOrDefault((owner, id))?.FolderOverride ?? item.AdditionalFolders;
        return extras.Insert(0, item.RootPath);
    }

    // Only call after a confirmed launch. Never promote private folders to shared defaults.
    internal void RecordLaunch(Guid id, ProjectOwner owner, ImmutableArray<string>? folderOverride)
    {
        CheckOwner(owner);
        var project = Get(id);
        if (folderOverride is { } folders)
        {
            folderOverride = NormalizeFolders(folders);
            ValidateFolders(project.RootPath, folderOverride.Value);
        }
        long count = _history.GetValueOrDefault((owner, id))?.LaunchCount ?? 0;
        _history[(owner, id)] = new(id, owner, DateTimeOffset.UtcNow, 0, checked(count + 1), folderOverride);
    }

    internal bool Forget(ProjectOwner owner, Guid id)
    {
        CheckOwner(owner);
        if (!_history.Remove((owner, id))) return false;
        if (Get(id) is { Origin: ProjectOrigin.Imported, IsFavorite: false } &&
            !_history.Keys.Any(k => k.Id == id)) _projects.Remove(id);
        return true;
    }

    internal bool ForgetAccount(ProjectOwner owner)
    {
        CheckOwner(owner);
        var affected = _history.Keys.Where(k => k.Owner == owner).Select(k => k.Id).ToArray();
        var removed = _migrated.Remove(owner);
        if (affected.Length == 0) return removed;
        foreach (var id in affected) _history.Remove((owner, id));
        var retained = _history.Keys.Select(k => k.Id).ToHashSet();
        foreach (var id in affected)
            if (!retained.Contains(id) && Get(id) is { Origin: ProjectOrigin.Imported, IsFavorite: false })
                _projects.Remove(id);
        return true;
    }

    private static void CheckOwner(ProjectOwner owner)
    {
        if (owner.AccountId == Guid.Empty ||
            (owner.Provider is not (AiProvider.GeminiApi or AiProvider.OpenAiApi) && ProviderRegistry.BuiltIn(owner.Provider)?.Connection
                is not (ProviderConnection.CodexCli or ProviderConnection.Antigravity)))
            throw new InvalidDataException("Invalid project owner.");
    }

    private static string CleanName(string name) => string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl)
        ? throw new InvalidDataException("Invalid project name.") : name.Trim();

    private static void Validate(Project item)
    {
        if (item == null || item.Id == Guid.Empty || !Enum.IsDefined(item.Origin) ||
            CleanName(item.Name) != item.Name ||
            item.CreatedAt == default || item.UpdatedAt == default || (item.RootPath != null && item.RootPath != Normalize(item.RootPath)) ||
            item.Badge is < 0 or > 4 || item.Description?.Any(char.IsControl) == true)
            throw new InvalidDataException("Invalid project.");
        ValidateFolders(item.RootPath, item.AdditionalFolders);
    }

    private static void ValidateFolders(string? root, ImmutableArray<string> folders)
    {
        if (folders.IsDefault || folders.Length >= MaxFolders) throw new InvalidDataException("Invalid folder count.");
        if (root == null)
        {
            if (folders.Length != 0) throw new InvalidDataException("Additional folders require a root.");
            return;
        }
        var seen = new HashSet<string>(Paths) { root };
        foreach (string folder in folders)
            if (Normalize(folder) != folder || !seen.Add(folder))
                throw new InvalidDataException("Duplicate or noncanonical folder.");
    }

    private static ImmutableArray<string> NormalizeFolders(ImmutableArray<string> folders)
    {
        if (folders.IsDefault || folders.Length >= MaxFolders) throw new InvalidDataException("Invalid folder count.");
        return [.. folders.Select(Normalize)];
    }

    private static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl) || !Path.IsPathFullyQualified(path))
            throw new InvalidDataException("Invalid project path.");
        // Lexically collapsing ".." after a symlink could silently select a different folder.
        if (path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains(".."))
            throw new InvalidDataException("Unexpected parent traversal.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
}
