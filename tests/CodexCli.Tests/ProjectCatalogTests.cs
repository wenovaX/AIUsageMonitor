using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AIUsageMonitor.Services;

internal static class ProjectCatalogTests
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    private static async Task Reject<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    internal static async Task RunAsync()
    {
        string data = AppDataPaths.DataDirectory;
        Directory.CreateDirectory(data);
        string path = Path.Combine(data, ProjectStore.FileName);
        string root = Path.Combine(data, "한글 project");
        string other = root + " 2";
        string shared = root + " shared";
        string personal = root + " private";
        string sentinel = Path.Combine(Directory.CreateDirectory(root).FullName, "keep.txt");
        File.WriteAllText(sentinel, "keep");
        var store = new ProjectStore();
        long revision = ProjectStore.Revision;
        await store.UpdateIfAsync(_ => false);
        await Reject<InvalidDataException>(() => store.UpdateAsync(_ => throw new InvalidDataException()));
        Check(ProjectStore.Revision == revision, "Skipped or failed write invalidated the tab");
        var first = new ProjectOwner(AiProvider.Codex, Guid.NewGuid());
        var second = first with { AccountId = Guid.NewGuid() };
        var agy = first with { Provider = AiProvider.Antigravity };
        Check((await store.ReadAsync()).Projects.Count == 0 && !File.Exists(path), "Read created a catalog");
        await store.UpdateAsync(c =>
        {
            var added = c.Add(" Test ", root + Path.DirectorySeparatorChar, [shared]);
            c.RecordLaunch(added.Id, first, [personal]);
            c.RecordLaunch(added.Id, first, [personal]);
            c.RecordLaunch(added.Id, second, []);
            c.RecordLaunch(added.Id, agy, null);
        });

        var reopened = await new ProjectStore().ReadAsync();
        Check(ProjectStore.Revision == revision + 1, "Committed catalog did not invalidate the tab exactly once");
        var item = reopened.Projects.Single(p => p.RootPath == root);
        Check(item.Name == "Test" && reopened.Recent(first).Single().LaunchCount == 2, "Lost launch history");
        Check(reopened.FoldersFor(item.Id, first).SequenceEqual([root, personal]), "Owner override");
        Check(reopened.FoldersFor(item.Id, second).SequenceEqual([root]), "Empty override inherited folders");
        Check(reopened.FoldersFor(item.Id, agy).SequenceEqual([root, shared]), "Providers shared private folders");
        var rows = reopened.OrderedRows();
        Check(rows.Length == reopened.Projects.Count &&
            rows.Single(r => r.Item.Id == item.Id).Last?.LastLaunchedAt == reopened.Snapshot().History
                .Where(h => h.ProjectId == item.Id).Max(h => h.LastLaunchedAt), "Latest launch index");
        // Old histories have an order but no trustworthy wall-clock timestamp.
        var legacyA = item with { Id = Guid.NewGuid(), RootPath = other, Origin = ProjectOrigin.Imported };
        var legacyB = item with { Origin = ProjectOrigin.Imported };
        var imported = new ProjectCatalog(new ProjectDocument(1, [legacyA, legacyB],
            [new(legacyA.Id, first, null, 1, 0, []), new(legacyB.Id, first, null, 0, 0, [personal])]));
        Check(imported.Recent(first).First().ProjectId == legacyB.Id &&
            imported.Recent(first).All(row => row.LastLaunchedAt == null), "Invented a legacy timestamp or lost order");
        imported.Edit(legacyB.Id, legacyB.Name, legacyB.RootPath, legacyB.AdditionalFolders, true);
        imported.ForgetAccount(first);
        Check(imported.Projects.Single().Id == legacyB.Id && !imported.Recent(first).Any(),
            "Lost favorite or retained deleted account history");

        var before = File.ReadAllText(path);
        var preMigration = JsonNode.Parse(before)!.AsObject();
        preMigration.Remove("MigratedOwners");
        preMigration["Version"] = 1;
        foreach (var row in preMigration["Projects"]!.AsArray())
        {
            row!.AsObject().Remove("Description");
            row.AsObject().Remove("Badge");
        }
        File.WriteAllText(path, preMigration.ToJsonString());
        var generated = new ProjectTestJson(new JsonSerializerOptions { RespectRequiredConstructorParameters = true });
        var oldDocument = JsonSerializer.Deserialize(preMigration.ToJsonString(), generated.ProjectDocument)!;
        Check(new ProjectCatalog(oldDocument).Recent(first).Single().LaunchCount == 2,
            "Generated JSON reader lost a catalog without receipts");
        var baseline = await store.ReadAsync();
        Check(!baseline.Migrated(first) && baseline.Recent(first).Single().LaunchCount == 2,
            "Could not reopen a catalog created before receipts");
        File.WriteAllText(path, before);
        await store.UpdateAsync(c =>
        {
            var duplicate = c.Add("duplicate", Path.Combine(root, "."), []);
            var blank = c.Add("ideas", null, [], description: "notes", badge: 2);
            c.RecordLaunch(blank.Id, second, null);
            c.RecordLaunch(duplicate.Id, second, [personal]);
        });
        var profiles = await store.ReadAsync();
        var empty = profiles.Projects.Single(p => p.RootPath == null);
        Check(empty.Description == "notes" && empty.Badge == 2 && profiles.FoldersFor(empty.Id, second).IsEmpty &&
            profiles.Projects.Count(p => p.RootPath == root) == 2 && profiles.FoldersFor(item.Id, second).Length == 1,
            "Profiles merged or shared folders");
        profiles.Edit(empty.Id, "renamed", other, [], false);
        Check(profiles.FoldersFor(empty.Id, second).Single() == other, "Failed to attach a folder");
        profiles.Edit(empty.Id, "renamed", null, [], false);
        Check(profiles.FoldersFor(empty.Id, second).IsEmpty, "Failed to detach folder");
        File.WriteAllText(path, before);
        await Reject<InvalidDataException>(() => store.UpdateAsync(c => c.Add("bad", null, [shared])));
        await Reject<InvalidDataException>(() => store.UpdateAsync(c => c.Add(" ", null, [])));
        foreach (string invalid in new[] { "relative", root + "\0", Path.Combine(root, "..", "surprise") })
            await Reject<InvalidDataException>(() => store.UpdateAsync(c => c.Add("bad", invalid, [])));
        await Reject<InvalidDataException>(() => store.UpdateAsync(c => c.Add("bad", other, [shared, shared])));
        await Reject<InvalidDataException>(() => store.UpdateAsync(c => c.Edit(item.Id, "bad", root, [root], true)));
        await Reject<InvalidDataException>(() => store.UpdateAsync(c => c.RecordLaunch(item.Id, default, [])));
        await Reject<InvalidDataException>(() => store.UpdateAsync(c =>
            c.RecordLaunch(item.Id, first, [.. Enumerable.Range(0, ProjectCatalog.MaxFolders).Select(i => other + i)])));
        using var cancel = new CancellationTokenSource();
        await Reject<OperationCanceledException>(() => store.UpdateAsync(c => { c.Remove(item.Id); cancel.Cancel(); }, cancel.Token));
        Check(File.ReadAllText(path) == before, "Rejected edit modified the store");

        await store.UpdateAsync(c => c.Edit(item.Id, "renamed", other, [shared], true));
        Check((await store.ReadAsync()).Projects.Single(p => p.RootPath == other) is { IsFavorite: true, Name: "renamed" } updated &&
            updated.Id == item.Id, "Edit changed identity");
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            new ProjectStore().UpdateAsync(c => c.Add($"p{i}", root + i, []))));
        Check((await store.ReadAsync()).Projects.Count == 13, "Concurrent updates lost a project");
        await store.UpdateAsync(c =>
        {
            var old = c.Add("legacy", root, [], ProjectOrigin.Imported);
            c.RecordLaunch(old.Id, first, [personal]);
            c.RecordLaunch(old.Id, second, []);
            c.ForgetAccount(first);
        });
        var after = await store.ReadAsync();
        Check(!after.Recent(first).Any() && after.Recent(second).Count() == 2 &&
            after.Recent(agy).Count() == 1 && after.Projects.Any(p => p.RootPath == root), "Deleted another account's data");
        await store.UpdateAsync(c => c.ForgetAccount(second));
        Check(!(await store.ReadAsync()).Projects.Any(p => p.RootPath == root), "Unreferenced import left behind");
        await store.UpdateAsync(c => c.Remove(item.Id));
        Check(!(await store.ReadAsync()).Recent(agy).Any() && File.ReadAllText(sentinel) == "keep", "Removal crossed boundary");

        var tree = JsonNode.Parse(before)!;
        tree["Version"] = 3;
        await Corrupt<InvalidDataException>(tree.ToJsonString());
        tree["Version"] = 1;
        tree["History"]![0]!["ProjectId"] = Guid.NewGuid();
        await Corrupt<InvalidDataException>(tree.ToJsonString());
        await Corrupt<JsonException>("{");
        await Corrupt<JsonException>("{}");
        await Corrupt<JsonException>(before.Replace("\"Version\":2", "\"Version\":1,\"Version\":2"));
        tree = JsonNode.Parse(before)!;
        tree["History"]![1]!.AsObject().Remove("FolderOverride");
        await Corrupt<JsonException>(tree.ToJsonString());
        tree = JsonNode.Parse(before)!;
        // No conflicting agy entry to mask a default provider.
        tree["History"] = new JsonArray(tree["History"]![0]!.DeepClone());
        tree["History"]![0]!["Owner"]!.AsObject().Remove("Provider");
        await Corrupt<JsonException>(tree.ToJsonString());

        async Task Corrupt<T>(string invalid) where T : Exception
        {
            File.WriteAllText(path, invalid);
            await Reject<T>(() => store.UpdateAsync(c => c.Add("replacement", other, [])));
            Check(File.ReadAllText(path) == invalid, "Damaged input overwritten");
        }

        File.Delete(path);
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(path, sentinel);
            try { await Reject<IOException>(() => store.UpdateAsync(c => c.Add("linked", other, []))); }
            finally { File.Delete(path); }
            Check(File.ReadAllText(sentinel) == "keep", "Linked file changed");
        }
        Console.WriteLine("PASS project catalog persistence, owner isolation, conflicts, cancellation and invalid inputs");
#if MAC_PERSONAL || WINDOWS_PROJECTS
        await LegacyOwnerAsync(data, store);
#endif
    }

#if MAC_PERSONAL || WINDOWS_PROJECTS
    private static async Task LegacyOwnerAsync(string data, ProjectStore store)
    {
        const string legacyId = "legacy-codex-id";
        var profile = Guid.NewGuid();
        var account = new Models.CodexAccount { id = legacyId, CliProfileId = profile };
        var home = Directory.CreateDirectory(LocalAppData.ProfileDirectory(profile)).FullName;
        var root = Path.Combine(data, "legacy-project");
        var path = Path.Combine(data, ProjectStore.FileName);
        var legacy = Path.Combine(home, ProjectMigration.LegacyName);
        JsonFileUtility.Write<string[][]>(legacy, [[root]]);
        // Pin the persisted identifier across releases and operating systems.
        var owner = new ProjectOwner(AiProvider.Codex, new("bed5ec04-67dc-85cd-bda0-32c2503c5b00"));
        Check(ProjectOwner.ForAccount(AiProvider.Codex, legacyId.ToUpperInvariant()) == owner &&
            ProjectOwner.ForAccount(AiProvider.Codex, legacyId + "2") != owner &&
            ProjectOwner.ForAccount(AiProvider.Codex, profile.ToString("N")) == new ProjectOwner(AiProvider.Codex, profile) &&
            ProjectOwner.ForAccount(AiProvider.Antigravity, profile.ToString("D")) == new ProjectOwner(AiProvider.Antigravity, profile),
            "Changed legacy or GUID account mapping");
        Check(ProjectOwner.ForAccount(AiProvider.Antigravity, legacyId) == null &&
            ProjectOwner.ForAccount(AiProvider.Antigravity, Guid.Empty.ToString()) == null &&
            ProjectOwner.ForAccount(AiProvider.Codex, " ") == null &&
            ProjectOwner.ForAccount(AiProvider.GeminiApi, profile.ToString()) == null, "Accepted invalid project owner");
        await ProjectMigration.RunAsync([account], []);
        var catalog = await store.ReadAsync();
        Check(catalog.Migrated(owner) && catalog.Recent(owner).Count() == 1, "Missing legacy project owner");
        Check(account.id == legacyId && account.CliProfileId == profile &&
            !File.ReadAllText(path).Contains(legacyId, StringComparison.OrdinalIgnoreCase), "Exposed or replaced legacy ID");
        var item = catalog.Recent(owner).Single().ProjectId;
        await new TerminalProjects(owner).RememberAsync(new(item, [root]));
        var other = new ProjectOwner(AiProvider.Codex, Guid.NewGuid());
        await store.UpdateAsync(c => c.RecordLaunch(item, other, null));
        var cleanup = new AccountCleanup(new TokenStorageService(), (_, _) => Task.CompletedTask,
            _ => Task.CompletedTask, _ => throw new Exception("Unexpected agy cleanup"));
        var receipt = Path.Combine(data, $"cleanup-{Guid.NewGuid():N}.json");
        JsonFileUtility.Write(receipt, new AccountCleanup.Target(AiProvider.Codex, legacyId, profile));
        await cleanup.RetryAsync();
        catalog = await store.ReadAsync();
        Check(!catalog.Migrated(owner) && !catalog.Recent(owner).Any() && catalog.Recent(other).Count() == 1 &&
            !File.Exists(receipt), "Legacy cleanup crossed account boundaries");
        File.Delete(path);
        File.Delete(legacy);
        Directory.Delete(home);
        Console.WriteLine("PASS legacy project owner, migration, launch, cleanup and ID preservation");
    }
#endif
}

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ProjectDocument))]
internal partial class ProjectTestJson : JsonSerializerContext;
