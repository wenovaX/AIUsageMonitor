#if MAC_PERSONAL || WINDOWS_PROJECTS
namespace AIUsageMonitor.Services;

internal sealed record TerminalRun(Task<bool> Failed);
internal sealed record TerminalConversation(Guid Id, DateTimeOffset UpdatedAt);

#if WINDOWS_PROJECTS
// The latest shortcut is an alias for a verified, folder-scoped row. Only a
// dated selection may be removed, even when it happens to be the latest one.
internal sealed class TerminalConversationChoices(AiProvider provider, IEnumerable<TerminalConversation> verified)
{
    internal IReadOnlyList<TerminalConversation> Rows { get; } = verified.Where(row => row.Id != Guid.Empty)
        .OrderByDescending(row => row.UpdatedAt).DistinctBy(row => row.Id).ToArray();
    internal bool HasLatest => Rows.Count > 0 && provider is AiProvider.Antigravity or AiProvider.GeminiApi;

    internal TerminalConversation? Selected(int index, bool forLaunch = false)
    {
        if (HasLatest && index == 1) return forLaunch ? Rows[0] : null;
        int row = index - (HasLatest ? 2 : 1);
        return row >= 0 && row < Rows.Count ? Rows[row] : null;
    }
}
#endif

// Codex accepts a separate effort setting. agy advertises concrete model IDs,
// so keep the original ID for every selectable variant, including the base.
internal sealed record TerminalModel(string Id, string[] Efforts)
{
    private Dictionary<string, string>? Variants { get; init; }
    internal bool HasDefault => Variants == null || Variants.ContainsKey("");

    internal TerminalLaunchOptions? Choose(int index, Guid? conversation)
    {
        if (HasDefault && index == 0) return new(Id, conversation);
        if (HasDefault) index--;
        if (index < 0 || index >= Efforts.Length) return null;
        var level = Efforts[index];
        if (Variants == null) return new(Id, conversation, level);
        return Variants.TryGetValue(level, out var original) ? new(original, conversation) : null;
    }

    internal static TerminalModel[] FromAgy(string? output)
    {
        var groups = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var id in TerminalLaunchOptions.AgyModelIds(output))
        {
            int dash = id.LastIndexOf('-');
            var suffix = dash > 0 ? id[(dash + 1)..].ToLowerInvariant() : "";
            if (!TerminalLaunchOptions.AgyEfforts.Contains(suffix)) suffix = "";
            var family = suffix.Length == 0 ? id : id[..dash];
            if (!groups.TryGetValue(family, out var variants))
                groups.Add(family, variants = new(StringComparer.Ordinal));
            variants.TryAdd(suffix, id);
        }
        return groups.Select(pair => new TerminalModel(pair.Key,
            TerminalLaunchOptions.AgyEfforts.Where(pair.Value.ContainsKey).ToArray()) { Variants = pair.Value }).ToArray();
    }
}

internal sealed record TerminalLaunchOptions(string? Model = null, Guid? Conversation = null, string? CodexEffort = null)
{
    internal bool WithContext { get; init; }
    internal static readonly string[] CodexEfforts = ["none", "minimal", "low", "medium", "high", "xhigh", "max", "ultra"];
    internal static readonly string[] AgyEfforts = ["none", "low", "medium", "high", "xhigh", "max"];

    internal static bool IsValidModel(string? model) =>
        model is { Length: > 0 and <= 128 } && char.IsAsciiLetterOrDigit(model[0]) &&
        model.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':' or '/');

    // agy models is a terminal table, not JSON. Only consume the ID column.
    internal static string[] AgyModelIds(string? output)
    {
        if (output is not { Length: > 0 and <= 262144 }) return [];
        var plain = System.Text.RegularExpressions.Regex.Replace(output, @"\x1b\[[0-9;?]*[a-zA-Z]", "");
        var ids = new List<string>();
        using var reader = new StringReader(plain);
        while (ids.Count < 128 && reader.ReadLine() is { } line)
        {
            var text = line.Trim().TrimStart('*', '✓', '●').TrimStart();
            int end = text.IndexOfAny([' ', '\t']);
            if (end <= 0 || (text[end] != '\t' && !char.IsWhiteSpace(text[end + 1]))) continue;
            var id = text[..end];
            if (IsValidModel(id) && !id.Equals("id", StringComparison.OrdinalIgnoreCase)
                && !id.Equals("model", StringComparison.OrdinalIgnoreCase)) ids.Add(id);
        }
        return ids.Distinct(StringComparer.Ordinal).ToArray();
    }

    internal void AppendTo(System.Diagnostics.ProcessStartInfo start, AiProvider provider)
    {
        if (CodexEffort != null)
        {
            if (provider is not (AiProvider.Codex or AiProvider.OpenAiApi) ||
                !IsValidModel(Model) || !CodexEfforts.Contains(CodexEffort))
                throw new InvalidDataException();
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add($"model_reasoning_effort='{CodexEffort}'");
        }
        if (Model != null)
        {
            if (!IsValidModel(Model)) throw new InvalidDataException();
            start.ArgumentList.Add("--model");
            start.ArgumentList.Add(Model);
        }
        if (Conversation is Guid thread)
        {
            if (thread == Guid.Empty) throw new InvalidDataException();
            start.ArgumentList.Add(provider switch
            {
                AiProvider.Codex or AiProvider.OpenAiApi => "resume",
                AiProvider.Antigravity or AiProvider.GeminiApi => "--conversation",
                _ => throw new InvalidDataException()
            });
            start.ArgumentList.Add(thread.ToString("D"));
        }
    }
}

internal sealed record ProjectLaunch(Guid? Id, string[] Folders)
{
    internal static ProjectLaunch Quick => new(null, []);
}

// Only a project ID can select a history. Paths and labels are not identities.
internal sealed class TerminalProjects(ProjectOwner owner)
{
    internal const int MaxFolders = ProjectCatalog.MaxFolders;
    private readonly ProjectStore _store = new();

    internal static string[] Resolve(string[] project, Func<string, string> resolve)
    {
        if (project is not { Length: > 0 and <= MaxFolders } ||
            project.Distinct(StringComparer.Ordinal).Count() != project.Length)
            throw new InvalidDataException();
        foreach (var folder in project)
            if (string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(folder) || folder.Any(char.IsControl) ||
                resolve(folder) != folder) throw new InvalidDataException();
        return project;
    }

    internal static string[] Row(ProjectCatalog catalog, Project project, ProjectOwner owner) =>
        [project.Id.ToString("N"), project.Name, .. catalog.FoldersFor(project.Id, owner)];

    internal async Task<(string[][] Rows, int RecentCount)> ChoicesAsync(Guid? selected = null)
    {
        var catalog = await _store.ReadAsync();
        if (selected is Guid id) return ([Row(catalog, catalog.Get(id), owner)], 0);
        var recent = catalog.Recent(owner).Select(h => catalog.Get(h.ProjectId)).ToArray();
        var saved = catalog.Projects.Where(p => p.Origin == ProjectOrigin.Manual || p.IsFavorite)
            .OrderByDescending(p => p.IsFavorite).ThenBy(p => p.Name);
        var rows = recent.Concat(saved).DistinctBy(p => p.Id).Select(p => Row(catalog, p, owner)).ToArray();
        return (rows, recent.Length);
    }

    internal Task RememberAsync(ProjectLaunch launch)
    {
        if (launch.Id is not Guid id)
            return launch.Folders.Length == 0 ? Task.CompletedTask : throw new InvalidDataException();
        return _store.UpdateAsync(catalog =>
        {
            var project = catalog.Get(id);
            if (launch.Folders.FirstOrDefault() != project.RootPath) throw new InvalidDataException();
            var extras = launch.Folders.Skip(1).ToArray();
            // Keep an explicit legacy override, even if it currently equals the shared default.
            var previous = catalog.HistoryFor(id, owner);
            catalog.RecordLaunch(id, owner, previous?.FolderOverride == null && extras.SequenceEqual(project.AdditionalFolders)
                ? null : [.. extras]);
        });
    }

    internal Task ForgetAsync(Guid[] ids) => _store.UpdateIfAsync(catalog =>
    {
        bool changed = false;
        foreach (var id in ids) changed |= catalog.Forget(owner, id);
        return changed;
    });
}
#endif
