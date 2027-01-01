using AIUsageMonitor.Services;

internal static class AgyDisplayTests
{
    internal static async Task RunAsync()
    {
        Directory.CreateDirectory(AppDataPaths.DataDirectory);
        var path = AppDataPaths.GetDataFilePath("accounts.json");
        var backup = AppDataPaths.GetDataFilePath("import.json");
        var a = Guid.NewGuid().ToString();
        var b = Guid.NewGuid().ToString();
        File.WriteAllText(path, $$"""[{"id":"{{a}}","email":"a@example.invalid","AgyLinked":false}]""");
        File.WriteAllText(backup, $$"""[{"id":"{{b}}","email":"b@example.invalid","AgyLinked":true}]""");
        int probes = 0;
        bool linked = true;
        var google = new AccountManagerService(new TokenStorageService())
        {
            ProbeAgyLink = id =>
            {
                if (!Thread.CurrentThread.IsThreadPoolThread) throw new Exception("UI-thread profile read");
                Interlocked.Increment(ref probes);
                return linked && id == a;
            }
        };
        await google.LoadAccountsAsync();
        await google.ImportAccountsAsync(backup);
        if (probes != 2 || google.Accounts.Count != 2 || File.ReadAllText(path).Contains("AgyLinked"))
            throw new Exception("Unexpected profile probe count or saved connection flag.");

        var directory = new AccountDirectory(google.Accounts, []);
        var snapshots = new ProviderSnapshots();
        var original = google.Accounts.Single(x => x.id == a);
        for (int i = 0; i < 20; i++)
        {
            snapshots.Invalidate(original);
            var cards = snapshots.Read(directory, i % 2 == 0);
            if (!cards.Single(x => x.Id == a).AgyLinked || cards.Single(x => x.Id == b).AgyLinked || probes != 2)
                throw new Exception("Projection read a profile or trusted a backup flag.");
        }
        linked = false;
        await google.RemoveAccountEntryAsync(a);
        if (snapshots.Read(directory, false).Single().AgyLinked) throw new Exception("Deleted link survived.");
        File.WriteAllText(backup, $$"""[{"id":"{{a}}","email":"a@example.invalid"}]""");
        await google.ImportAccountsAsync(backup);
        original.AgyLinked = true;
        if (snapshots.Read(directory, false).Any(x => x.AgyLinked) || probes != 3)
            throw new Exception("A stale result reached a replacement row.");
        Console.WriteLine("PASS agy link display, import, zero probes during rendering, removal and stale replacement");
    }
}
