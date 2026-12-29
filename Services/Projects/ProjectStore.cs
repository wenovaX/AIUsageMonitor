using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIUsageMonitor.Services;

// One file for projects and owner-specific associations. The active storage session
// excludes other app instances. Serialize in-process read/modify/write transactions too.
internal sealed class ProjectStore
{
    // All catalog writers share this gate. Publish a new UI revision only
    // after the atomic replacement succeeds, including migration and cleanup.
    private static long _revision;
    internal static long Revision => Interlocked.Read(ref _revision);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal const string FileName = "projects-v1.json";
    private readonly string _path = Path.Combine(AppDataPaths.DataDirectory, FileName);

    private void CheckPath()
    {
        StorageLocation.RequireActiveStore();
        if (new DirectoryInfo(AppDataPaths.DataDirectory).LinkTarget != null ||
            new FileInfo(_path).LinkTarget != null)
            throw new IOException("Unexpected link in project storage.");
    }

    // A missing catalog is a new installation. Never overwrite an unreadable or future version.
    internal async Task<ProjectCatalog> ReadAsync()
    {
        CheckPath();
        ProjectDocument? document;
        try { document = await JsonFileUtility.ReadAsync<ProjectDocument>(_path, Options).ConfigureAwait(false); }
        catch (FileNotFoundException) { return new ProjectCatalog(); }
        CheckPath();
        return new ProjectCatalog(document ?? throw new InvalidDataException("Empty project document."));
    }

    internal Task UpdateAsync(Action<ProjectCatalog> edit, CancellationToken token = default) =>
        UpdateIfAsync(catalog => { edit(catalog); return true; }, token);

    internal async Task UpdateIfAsync(Func<ProjectCatalog, bool> edit, CancellationToken token = default)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var catalog = await ReadAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!edit(catalog)) return;
            token.ThrowIfCancellationRequested();
            CheckPath();
            await JsonFileUtility.WriteAsync(_path, catalog.Snapshot(), Options, (staged, expected) =>
            {
                // Verify the receipt and the imported rows together before a single atomic rename.
                var actual = JsonFileUtility.ReadText(staged);
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                    throw new InvalidDataException("Incomplete project write.");
                _ = new ProjectCatalog(JsonFileUtility.Deserialize<ProjectDocument>(actual, Options)
                    ?? throw new InvalidDataException("Empty project document."));
                token.ThrowIfCancellationRequested();
                CheckPath();
            }).ConfigureAwait(false);
            Interlocked.Increment(ref _revision);
        }
        finally { Gate.Release(); }
    }
}
