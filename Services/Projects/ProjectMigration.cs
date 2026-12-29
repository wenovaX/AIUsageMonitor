#if MAC_PERSONAL || WINDOWS_PROJECTS
using System.Text.Json;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

// Only follow references from the loaded account lists. Never enumerate abandoned
// profile generations or infer ownership from a directory name, email or CLI login.
internal static class ProjectMigration
{
    internal const string LegacyName = ".aiusage-projects.json";
    private readonly record struct Source(ProjectOwner Owner, Guid? Profile);

    internal static Task RunAsync(IEnumerable<CodexAccount> codex, IEnumerable<CloudAccount> agy)
    {
        // Snapshot on the dispatcher before doing file I/O on the worker.
        var sources = new List<Source>();
        foreach (var account in codex)
            if (account.CliProfileId is Guid profile && profile != Guid.Empty &&
                ProjectOwner.ForAccount(AiProvider.Codex, account.id) is { } owner)
                sources.Add(new(owner, profile));
        foreach (var account in agy)
            if (ProjectOwner.ForAccount(AiProvider.Antigravity, account.id) is { } owner)
                sources.Add(new(owner, null));

        if (sources.Count == 0) return Task.CompletedTask;
        return Task.Run(() => new ProjectStore().UpdateIfAsync(catalog => Merge(catalog, sources)));
    }

    private static bool Merge(ProjectCatalog catalog, List<Source> sources)
    {
        var changed = false;
        var owners = sources.CountBy(s => s.Owner).ToDictionary();
        var profiles = sources.Where(s => s.Profile.HasValue).CountBy(s => s.Profile!.Value).ToDictionary();
        foreach (var source in sources)
        {
            if (catalog.Migrated(source.Owner)) continue;
            if (owners[source.Owner] != 1 || (source.Profile is Guid key && profiles[key] != 1))
            {
                Log.Error("Skipped ambiguous project history owner");
                continue;
            }
            try
            {
                var home = source.Profile is Guid profile ? LocalAppData.CheckedProfileDirectory(profile)
                    : AntigravityProfiles.Current.CurrentHome(source.Owner.AccountId.ToString());
                if (home == null) continue;
                var file = new FileInfo(Path.Combine(home, LegacyName));
                if (file.LinkTarget != null) throw new IOException("Unexpected project history link.");
                if (!file.Exists) continue;
                if (file.Length > 512 * 1024) throw new InvalidDataException("Project history too large.");
                var rows = JsonFileUtility.Read<string[][]>(file.FullName) ?? throw new InvalidDataException();
                changed |= catalog.Import(source.Owner, rows);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or JsonException or ArgumentException or FormatException or NotSupportedException)
            {
                // No receipt for this owner: retry after the input has been repaired.
                Log.Error($"Deferred project history import ({ex.GetType().Name})");
            }
        }
        return changed;
    }
}
#endif
