#if WINDOWS_PROJECTS
using AIUsageMonitor.Services;
using System.Text.Json;

internal static class ApiIdentityTests
{
    internal static async Task RunAsync()
    {
        var path = AppDataPaths.GetDataFilePath(ApiProjectUsageService.FileName);
        var original = File.ReadAllBytes(path);
        var id = Guid.NewGuid().ToString("N");
        var first = new ApiProjectAccount { Provider = AiProvider.OpenAiApi, id = id, ProtectedCredential = "one",
            OpenAiKeyFingerprint = new string('A', 64) };
        var collision = new ApiProjectAccount { Provider = first.Provider, id = id.ToUpperInvariant(),
            ProtectedCredential = "two", OpenAiKeyFingerprint = new string('B', 64) };
        var separate = new ApiProjectAccount { Provider = AiProvider.GeminiApi, id = id,
            ProtectedCredential = "three", GeminiKeyFingerprint = new string('C', 64) };
        string duplicate = JsonFileUtility.Serialize(new[] { first, collision });
        var cleanupId = Guid.NewGuid();
        var receipt = AppDataPaths.GetDataFilePath($"cleanup-{Guid.NewGuid():N}.json");
        try
        {
            foreach (var json in new[] { duplicate, "null", "[null]", "[{}]",
                JsonFileUtility.Serialize(new[] { new { first.Provider } }),
                JsonFileUtility.Serialize(new[] { new { id } }),
                JsonFileUtility.Serialize(new[] { new { first.Provider, id = "broken" } }) })
            {
                File.WriteAllText(path, json);
                var broken = new ApiProjectUsageService();
                await RejectAsync(broken.LoadAsync);
                await RejectAsync(broken.SaveAsync);
                await RejectAsync(() => broken.CommitAsync(first, "overwrite"));
                if (broken.Accounts.Count != 0 || File.ReadAllText(path) != json)
                    throw new Exception("Malformed API data changed");
            }
            File.WriteAllText(path, JsonFileUtility.Serialize(new[] { first, separate }));
            var service = new ApiProjectUsageService();
            await service.LoadAsync();
            if (service.Accounts.Count != 2) throw new Exception("API identities leaked across providers");
            await RejectAsync(() => service.CommitAsync(collision, "overwrite"));
            await service.SaveAsync();
            File.WriteAllText(path, duplicate);
            await RejectAsync(service.SaveAsync);
            var home = Directory.CreateDirectory(OpenAiTerminal.Home(cleanupId)).FullName;
            await JsonFileUtility.WriteAsync(receipt, new AccountCleanup.Target(first.Provider, cleanupId.ToString("N")));
            var cleanup = new AccountCleanup(new TokenStorageService(), (_, _) => Task.CompletedTask,
                _ => Task.CompletedTask, _ => { });
            try { await cleanup.RetryAsync(); throw new Exception("Ambiguous list allowed cleanup"); }
            catch (AggregateException) { }
            if (!File.Exists(receipt) || !Directory.Exists(home) || File.ReadAllText(path) != duplicate)
                throw new Exception("Lost recovery data");
            Directory.Delete(home);
            Console.WriteLine("PASS API owner validation, guarded saves and deferred cleanup");
        }
        finally
        {
            File.Delete(receipt);
            File.WriteAllBytes(path, original);
        }
    }

    private static async Task RejectAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException) { return; }
        throw new Exception("Accepted ambiguous API project identity");
    }
}
#endif
