namespace AIUsageMonitor.Services;

internal sealed class WorkspaceAliases
{
    private readonly string _path = Path.Combine(AppDataPaths.DataDirectory, "account_aliases.json");
    private readonly SemaphoreSlim _writer = new(1, 1);
    private Dictionary<string, string> _names = new(StringComparer.Ordinal);

    public WorkspaceAliases()
    {
        try
        {
            _names = Load();
        }
        catch (Exception ex)
        {
            Log.Error($"Could not load workspace aliases ({ex.GetType().Name})");
        }
    }

    public string? Read(ProviderAccount account) =>
        _names.TryGetValue(Key(account), out var alias) && !string.IsNullOrWhiteSpace(alias) ? alias : null;

    public Task SaveAsync(ProviderAccount account, string alias) => UpdateAsync(Key(account), alias);

    public Task RemoveAsync(AiProvider provider, string id) => UpdateAsync($"{provider}:{id}", string.Empty);

    private Dictionary<string, string> Load()
    {
        if (new FileInfo(_path).LinkTarget != null) throw new IOException();
        try { return JsonFileUtility.Read<Dictionary<string, string>>(_path) ?? throw new InvalidDataException(); }
        catch (FileNotFoundException) { return new(StringComparer.Ordinal); }
    }

    private async Task UpdateAsync(string key, string alias)
    {
        // Serialize saves and removals in submission order. Publish the new
        // snapshot on the caller's dispatcher only after atomic replacement.
        await _writer.WaitAsync();
        try
        {
            _names = await Task.Run(async () =>
            {
                var updated = Load();
                if (string.IsNullOrWhiteSpace(alias))
                {
                    if (!updated.Remove(key)) return updated;
                }
                else updated[key] = alias;
                await JsonFileUtility.WriteAsync(_path, updated);
                return updated;
            });
        }
        finally { _writer.Release(); }
    }

    private static string Key(ProviderAccount account) => $"{account.Provider}:{account.Id}";
}
