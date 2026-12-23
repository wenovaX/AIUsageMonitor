namespace AIUsageMonitor.Services;

internal sealed class WorkspaceAliases
{
    private readonly string _path = Path.Combine(AppDataPaths.DataDirectory, "account_aliases.json");
    private Dictionary<string, string> _names = new(StringComparer.Ordinal);

    public WorkspaceAliases()
    {
        try
        {
            if (File.Exists(_path))
                _names = JsonFileUtility.Read<Dictionary<string, string>>(_path) ?? _names;
        }
        catch (Exception ex)
        {
            Log.Error("Could not load workspace aliases", ex);
        }
    }

    public string? Read(ProviderAccount account) =>
        _names.TryGetValue(Key(account), out var alias) && !string.IsNullOrWhiteSpace(alias) ? alias : null;

    public void Save(ProviderAccount account, string alias) => Save(Key(account), alias);

    public void Remove(AiProvider provider, string id)
    {
        var key = $"{provider}:{id}";
        // A failed initial load must not make deletion silently succeed.
        if (new FileInfo(_path).LinkTarget != null) throw new IOException();
        try { _names = JsonFileUtility.Read<Dictionary<string, string>>(_path) ?? throw new InvalidDataException(); }
        catch (FileNotFoundException) { _names.Clear(); }
        if (_names.ContainsKey(key)) Save(key, string.Empty);
    }

    private void Save(string key, string alias)
    {
        var updated = new Dictionary<string, string>(_names, StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(alias))
            updated.Remove(key);
        else
            updated[key] = alias;

        var temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            JsonFileUtility.Write(temporary, updated);
            File.Move(temporary, _path, overwrite: true);
            _names = updated;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static string Key(ProviderAccount account) => $"{account.Provider}:{account.Id}";
}
