namespace AIUsageMonitor.Services;

// Only explicit deletions are retried. Never infer orphaned credentials from an empty UI.
internal sealed class AccountCleanup(
    TokenStorageService tokens, Action<AiProvider, string> removeAlias,
    Func<Guid, Task> deleteCodexProfile, Action<string> deleteAgyProfile)
{
    internal sealed record Target(AiProvider Provider, string Id, Guid? Profile = null, string? LegacyTokenKey = null);
    internal sealed record Owner(string id, Guid? CliProfileId, string? account_id);
    private static string Root => AppDataPaths.DataDirectory;

    internal async Task RemoveAsync(Target target, Func<Task> commitAccounts)
    {
        var path = Path.Combine(Root, $"cleanup-{Guid.NewGuid():N}.json");
        await JsonFileUtility.WriteAsync(path, target);
        await commitAccounts();
        await FinishAsync(path, target);
    }

    internal async Task RetryAsync()
    {
        var failures = new List<Exception>();
        foreach (var path in Directory.EnumerateFiles(Root, "cleanup-*.json"))
        {
            try
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path)["cleanup-".Length..], "N", out _))
                    continue;
                if (new FileInfo(path).LinkTarget != null) throw new IOException();
                var target = await JsonFileUtility.ReadAsync<Target>(path) ?? throw new InvalidDataException();
                await FinishAsync(path, target);
            }
            catch (Exception ex) { failures.Add(ex); }
        }
        if (failures.Count > 0) throw new AggregateException(failures);
    }

    private static async Task<Owner[]> OwnersAsync(string file)
    {
        var path = Path.Combine(Root, file);
        if (new FileInfo(path).LinkTarget != null) throw new IOException();
        try
        {
            var owners = await JsonFileUtility.ReadAsync<Owner[]>(path);
            if (owners == null || owners.Any(o => string.IsNullOrWhiteSpace(o?.id)))
                throw new InvalidDataException();
            return owners;
        }
        catch (FileNotFoundException) { return []; }
    }

    private async Task FinishAsync(string path, Target target)
    {
        if (target.Provider is not (AiProvider.Codex or AiProvider.Antigravity) ||
            string.IsNullOrWhiteSpace(target.Id)) throw new InvalidDataException();

        var google = await OwnersAsync("accounts.json");
        var codex = await OwnersAsync("codex_accounts.json");
        var owners = target.Provider == AiProvider.Codex ? codex : google;
        // An interrupted account-list write leaves the old account intact.
        if (owners.Any(o => o.id == target.Id))
        {
            File.Delete(path);
            return;
        }

        var failures = new List<Exception>();
        try { removeAlias(target.Provider, target.Id); }
        catch (Exception ex) { failures.Add(ex); }

        var keys = new HashSet<string>(StringComparer.Ordinal) { target.Id };
        if (target.Provider == AiProvider.Codex && !string.IsNullOrWhiteSpace(target.LegacyTokenKey))
            keys.Add(target.LegacyTokenKey);
        foreach (var key in keys)
        {
            if (google.Any(o => o.id == key) || codex.Any(o => o.id == key || o.account_id == key)) continue;
            try { await tokens.RemoveTokensCheckedAsync(key); }
            catch (Exception ex) { failures.Add(ex); }
        }

        try
        {
            if (target.Provider == AiProvider.Codex && target.Profile is Guid profile &&
                !codex.Any(o => o.CliProfileId == profile))
                await deleteCodexProfile(profile);
            if (target.Provider == AiProvider.Antigravity && Guid.TryParse(target.Id, out var id) &&
                !google.Any(o => Guid.TryParse(o.id, out var other) && id == other))
                await Task.Run(() => deleteAgyProfile(target.Id));
        }
        catch (Exception ex) { failures.Add(ex); }

        if (failures.Count > 0) throw new AggregateException(failures);
        File.Delete(path);
    }
}
