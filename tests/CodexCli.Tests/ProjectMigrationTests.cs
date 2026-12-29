#if MAC_PERSONAL
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

internal static class ProjectMigrationTests
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    internal static async Task RunAsync()
    {
        var data = AppDataPaths.DataDirectory;
        var path = Path.Combine(data, ProjectStore.FileName);
        var store = new ProjectStore();
        var first = new CodexAccount { CliProfileId = Guid.NewGuid() };
        var second = new CodexAccount { CliProfileId = Guid.NewGuid() };
        var bad = new CodexAccount { CliProfileId = Guid.NewGuid() };
        var redirected = new CodexAccount { CliProfileId = Guid.NewGuid() };
        var agy = new CloudAccount { id = first.id }; // identical local ID, different provider
        var a = new ProjectOwner(AiProvider.Codex, Guid.Parse(first.id));
        var b = new ProjectOwner(AiProvider.Codex, Guid.Parse(second.id));
        var g = new ProjectOwner(AiProvider.Antigravity, a.AccountId);
        var damaged = new ProjectOwner(AiProvider.Codex, Guid.Parse(bad.id));
        var linked = new ProjectOwner(AiProvider.Codex, Guid.Parse(redirected.id));
        var profile = Path.Combine(data, "agy-profiles", a.AccountId.ToString("N"));
        var generation = Guid.NewGuid().ToString("N");
        var active = Directory.CreateDirectory(Path.Combine(profile, generation)).FullName;
        var inactive = Directory.CreateDirectory(Path.Combine(profile, Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(profile, "current"), generation);
        string Legacy(CodexAccount row) => Path.Combine(
            Directory.CreateDirectory(LocalAppData.ProfileDirectory(row.CliProfileId!.Value)).FullName, ProjectMigration.LegacyName);
        Task Import() => ProjectMigration.RunAsync([first, second, bad, redirected], [agy]);
        var common = Path.Combine(data, "work", "같은 이름");
        var other = Path.Combine(data, "archive", "같은 이름");
        string extraA = common + " A", extraB = common + " B";
        var source = Legacy(first);
        var activeFile = Path.Combine(active, ProjectMigration.LegacyName);
        var sentinel = Path.Combine(active, "login-sentinel");
        File.WriteAllText(sentinel, "unchanged");

        await Import();
        Check(!File.Exists(path), "Empty profiles created a catalog");
        JsonFileUtility.Write<string[][]>(source, [[common, extraA, extraB], [other], [common, extraB]]);
        JsonFileUtility.Write<string[][]>(Legacy(second), [[common + Path.DirectorySeparatorChar]]);
        JsonFileUtility.Write<string[][]>(activeFile, [[common, extraB]]);
        JsonFileUtility.Write<string[][]>(Path.Combine(inactive, ProjectMigration.LegacyName), [[common + " stale"]]);
        File.WriteAllText(Legacy(bad), "[broken");
        File.CreateSymbolicLink(Legacy(redirected), source);
        var original = File.ReadAllBytes(source);
        var broken = new ProjectOwner(AiProvider.Codex, Guid.NewGuid());
        var clash = new CodexAccount { id = broken.AccountId.ToString(), CliProfileId = first.CliProfileId };
        await ProjectMigration.RunAsync([first, clash], []);
        Check(!File.Exists(path), "Ambiguous profile was imported");

        await Task.WhenAll(Import(), Import());
        var initial = File.ReadAllBytes(path);
        var catalog = await store.ReadAsync();
        Check(catalog.Projects.Count == 2 && catalog.Projects.Single(p => p.RootPath == common).AdditionalFolders.IsEmpty,
            "Merged by name, followed inactive home or shared private folders");
        var id = catalog.Projects.Single(p => p.RootPath == common).Id;
        Check(catalog.FoldersFor(id, a).SequenceEqual([common, extraA, extraB]) &&
              catalog.FoldersFor(id, b).SequenceEqual([common]) &&
              catalog.FoldersFor(id, g).SequenceEqual([common, extraB]), "Cross-account grant");
        Check(catalog.Recent(a).Select(row => row.ProjectId).SequenceEqual([id, catalog.Projects.Single(p => p.RootPath == other).Id]) &&
              catalog.Recent(a).All(row => row.LastLaunchedAt == null && row.LaunchCount == 0), "Lost legacy order");
        Check(!catalog.Migrated(linked) && !catalog.Migrated(damaged), "Bad source marked migrated");
        await Import();
        Check(initial.SequenceEqual(File.ReadAllBytes(path)), "Rewrote completed import");

        // Fail after parsing a valid first row; the entire profile must remain pending.
        JsonFileUtility.Write<string[][]>(Legacy(bad), [[other], ["relative"]]);
        await Import();
        Check(initial.SequenceEqual(File.ReadAllBytes(path)), "Partial profile committed");
        JsonFileUtility.Write<string[][]>(Legacy(bad), [[other]]);
        using var cancellation = new CancellationTokenSource();
        try
        {
            await store.UpdateIfAsync(c =>
            {
                c.Import(damaged, [[other]]);
                cancellation.Cancel();
                return true;
            }, cancellation.Token);
            throw new Exception("Canceled import committed");
        }
        catch (OperationCanceledException) { }
        Check(initial.SequenceEqual(File.ReadAllBytes(path)), "Cancellation persisted receipt");
        await Import();
        Check((await store.ReadAsync()).Migrated(damaged), "Repair was not retried");

        var picker = new TerminalProjects(a);
        Check(((await picker.ChoicesAsync()).Rows)[0].Skip(2).SequenceEqual([common, extraA, extraB]), "Picker did not read migration");
        await picker.ForgetAsync([id]);
        await Import();
        catalog = await store.ReadAsync();
        Check(catalog.Migrated(a) && ((await picker.ChoicesAsync()).Rows).Single()[2] == other &&
            catalog.FoldersFor(id, g).SequenceEqual([common, extraB]), "Forgotten project returned");
        await picker.RememberAsync(new(id, [common]));
        await Import();
        Check(((await picker.ChoicesAsync()).Rows)[0].Skip(2).SequenceEqual([common]) &&
            (await store.ReadAsync()).Recent(a).First().LaunchCount == 1, "Replayed stale override");
        Check(original.SequenceEqual(File.ReadAllBytes(source)) && File.ReadAllText(sentinel) == "unchanged",
            "Legacy data or login modified");

        // The staged write can fail after all rows have been merged. The prior file must stay usable.
        var saved = File.ReadAllBytes(path);
        try
        {
            await JsonFileUtility.WriteAsync(path, "invalid", verify: (_, _) => throw new IOException());
            throw new Exception("Failed verification published an invalid file");
        }
        catch (IOException) { }
        Check(saved.SequenceEqual(File.ReadAllBytes(path)) &&
              !Directory.EnumerateFiles(data, ProjectStore.FileName + ".*.tmp").Any(), "Staging rollback failed");
        File.Delete(Legacy(redirected));

        // A real cleanup receipt removes only the deleted provider's associations.
        var cleanup = new AccountCleanup(new TokenStorageService(), (_, _) => Task.CompletedTask,
            key => { LocalAppData.DeleteProfile(key); return Task.CompletedTask; },
            _ => throw new Exception("Unexpected agy cleanup"));
        var receipt = Path.Combine(data, $"cleanup-{Guid.NewGuid():N}.json");
        JsonFileUtility.Write(receipt, new AccountCleanup.Target(AiProvider.Codex, first.id, first.CliProfileId));
        await cleanup.RetryAsync();
        catalog = await store.ReadAsync();
        Check(!File.Exists(receipt) && !File.Exists(source) && !catalog.Migrated(a) && !catalog.Recent(a).Any() &&
            catalog.Migrated(g) && catalog.Migrated(b) && catalog.FoldersFor(id, g).SequenceEqual([common, extraB]) &&
            File.ReadAllText(sentinel) == "unchanged", "Cleanup affected a different owner or left private data");

        Directory.Delete(profile, true);
        foreach (var row in new[] { second, bad, redirected })
            Directory.Delete(Path.GetDirectoryName(Legacy(row))!, true);
        File.Delete(path);
        Console.WriteLine("PASS project migration: shared roots, private extras, active homes, corrupt/link/duplicate sources, atomic retry and no resurrection");
    }
}
#endif
