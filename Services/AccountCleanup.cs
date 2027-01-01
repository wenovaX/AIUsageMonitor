namespace AIUsageMonitor.Services;

// Only explicit deletions are retried. Never infer orphaned credentials from an empty UI.
internal sealed class AccountCleanup(
    TokenStorageService tokens, Func<AiProvider, string, Task> removeAlias,
    Func<Guid, Task> deleteCodexProfile, Action<string> deleteAgyProfile)
{
    internal sealed record Target(AiProvider Provider, string Id, Guid? Profile = null, string? LegacyTokenKey = null);
    internal sealed record Owner(string id, Guid? CliProfileId, string? account_id);
    private static string Root => AppDataPaths.DataDirectory;

    internal async Task RemoveAsync(Target target, Func<Task> commitAccounts)
    {
#if MAC_PERSONAL || WINDOWS_PROJECTS
        if (target.Provider == AiProvider.Codex) await TerminalProtection.RequireIdleAsync(target.Profile);
        if (target.Provider == AiProvider.Antigravity) await Task.Run(() => AntigravityProfiles.Current.RequireIdle(target.Id));
#endif
#if WINDOWS_PROJECTS
        if (target.Provider is AiProvider.GeminiApi or AiProvider.OpenAiApi &&
            ProjectOwner.ForAccount(target.Provider, target.Id) is { } owner)
            await ApiProjectUsageService.RequireIdleAsync(owner);
#endif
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
                var target = JsonFileUtility.Deserialize<Target>(await AccountFileReader.ReadTextAsync(path))
                    ?? throw new InvalidDataException();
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
            var owners = JsonFileUtility.Deserialize<Owner[]>(await AccountFileReader.ReadTextAsync(path));
            if (owners == null || owners.Any(o => string.IsNullOrWhiteSpace(o?.id)))
                throw new InvalidDataException();
            return owners;
        }
        catch (FileNotFoundException) { return []; }
    }

#if WINDOWS_PROJECTS
    // API credentials live in the account list, never in the OAuth token store.
    // Even removing the last key writes an empty list. A missing list is not
    // proof that the deletion committed, so keep its receipt and profile.
    private async Task FinishApiKeyAsync(string path, Target target)
    {
        if (target.Profile != null || target.LegacyTokenKey != null ||
            ProjectOwner.ForAccount(target.Provider, target.Id) is not { } owner)
            throw new InvalidDataException();
        StorageLocation.RequireActiveStore();
        var rows = await ApiProjectUsageService.ReadCheckedAsync(Path.Combine(Root, ApiProjectUsageService.FileName));
        if (!rows.Any(row => ProjectOwner.ForAccount(row.Provider, row.id) == owner))
        {
            await Task.Run(() =>
            {
                if (owner.Provider == AiProvider.OpenAiApi) OpenAiTerminal.Remove(owner.AccountId);
                else GeminiTerminal.Remove(owner.AccountId);
            });
            await new ProjectStore().UpdateIfAsync(c => c.ForgetAccount(owner));
            await removeAlias(target.Provider, target.Id);
        }
        StorageLocation.RequireActiveStore();
        File.Delete(path);
    }
#endif

    private async Task FinishAsync(string path, Target target)
    {
#if WINDOWS_PROJECTS
        if (target.Provider is AiProvider.GeminiApi or AiProvider.OpenAiApi)
        {
            await FinishApiKeyAsync(path, target);
            return;
        }
#endif
        if (target.Provider is not (AiProvider.Codex or AiProvider.Antigravity) ||
            string.IsNullOrWhiteSpace(target.Id)) throw new InvalidDataException();

        StorageLocation.RequireActiveStore();
        var google = await OwnersAsync("accounts.json");
        var codex = await OwnersAsync("codex_accounts.json");
        var owners = target.Provider == AiProvider.Codex ? codex : google;
        // An interrupted account-list write leaves the old account intact.
        if (owners.Any(o => o.id == target.Id))
        {
            File.Delete(path);
            return;
        }

#if MAC_PERSONAL || WINDOWS_PROJECTS
        // Leave the receipt intact so a later startup can retry after Terminal exits.
        var probe = target.Provider == AiProvider.Codex
            ? new TerminalProtection.Profile(target.Profile, null)
            : new TerminalProtection.Profile(null, target.Id);
        if (await Task.Run(probe.IsBusy)) return;
#endif
        var failures = new List<Exception>();
#if MAC_PERSONAL || WINDOWS_PROJECTS
        if (ProjectOwner.ForAccount(target.Provider, target.Id) is { } owner &&
            !owners.Any(o => ProjectOwner.ForAccount(target.Provider, o.id) == owner))
        {
            try { await new ProjectStore().UpdateIfAsync(c => c.ForgetAccount(owner)); }
            catch (Exception ex) { failures.Add(ex); }
        }
#endif
        try { await removeAlias(target.Provider, target.Id); }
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
        StorageLocation.RequireActiveStore();
        File.Delete(path);
    }
}
