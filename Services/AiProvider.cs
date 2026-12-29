namespace AIUsageMonitor.Services;

// Persisted in API projects and account aliases. Value 2 is retired.
internal enum AiProvider { Antigravity = 0, Codex = 1, OpenAiApi = 3, GeminiApi = 4 }

[Flags]
internal enum ProviderPlatform { Windows = 1, Mac = 2, Desktop = Windows | Mac }

internal enum ProviderConnection { Antigravity, CodexCli, ApiProject, Observation }

internal sealed record ProviderDescriptor(
    AiProvider Id, string Label, AiProvider Group, string Mark, string Theme,
    ProviderPlatform Platforms, ProviderConnection Connection, int Order,
    string? Heading = null, string? AddTextKey = null)
{
    internal bool CanRefresh => Connection != ProviderConnection.Observation;
    internal bool CanCopyKey => Connection == ProviderConnection.ApiProject;
    internal string AccentKey { get; } = Theme + "Accent";
    internal string TagKey { get; } = Theme + "Tag";
    internal string SecondaryKey { get; } = Theme + "Secondary";
    internal string DrawerKey { get; } = Theme + "Drawer";
}

// Provider IDs are storage keys. Presentation order and grouping are independent
// of their numeric values. Only group roots supply an add-menu heading.
internal sealed class ProviderRegistry
{
    private static readonly ProviderDescriptor[] BuiltIns =
    [
        new(AiProvider.Antigravity, "Antigravity", AiProvider.Antigravity, "✦", "Antigravity",
            ProviderPlatform.Desktop, ProviderConnection.Antigravity, 0, "Antigravity", "workspace.antigravity_account"),
        new(AiProvider.Codex, "Codex", AiProvider.Codex, ">_", "Codex",
            ProviderPlatform.Desktop, ProviderConnection.CodexCli, 1, "OpenAI"),
        new(AiProvider.OpenAiApi, "OpenAI API", AiProvider.Codex, "◇", "Codex",
            ProviderPlatform.Windows, ProviderConnection.ApiProject, 2),
        new(AiProvider.GeminiApi, "Gemini API", AiProvider.Antigravity, "✧", "Antigravity",
            ProviderPlatform.Windows, ProviderConnection.ApiProject, 3, AddTextKey: "workspace.gemini_key_account")
    ];

    internal static readonly ProviderPlatform Platform =
        OperatingSystem.IsMacCatalyst() ? ProviderPlatform.Mac : ProviderPlatform.Windows;
    internal static ProviderRegistry Default { get; } = new(Platform);
    private readonly Dictionary<AiProvider, ProviderDescriptor> _enabled;
    internal IReadOnlyList<ProviderDescriptor> Filters { get; }
    internal IReadOnlyList<ProviderDescriptor> AddOptions { get; }
    internal ProviderDescriptor this[AiProvider id] => _enabled[id];
    internal bool Supports(AiProvider id) => _enabled.ContainsKey(id);
    internal bool CanRefresh(AiProvider id) => _enabled.TryGetValue(id, out var entry) && entry.CanRefresh;

    internal ProviderRegistry(ProviderPlatform platform, params ProviderDescriptor[] additional)
    {
        var all = BuiltIns.Concat(additional).ToArray();
        if (all.Any(p => (int)p.Id < 0 || (int)p.Id == 2 || string.IsNullOrWhiteSpace(p.Label) ||
                         string.IsNullOrWhiteSpace(p.Mark) || string.IsNullOrWhiteSpace(p.Theme) ||
                         p.Platforms == 0 || (p.Platforms & ~ProviderPlatform.Desktop) != 0) ||
            all.DistinctBy(p => p.Id).Count() != all.Length || all.DistinctBy(p => p.Order).Count() != all.Length)
            throw new ArgumentException("Invalid or duplicate provider registration.");
        foreach (var item in all)
        {
            var root = all.FirstOrDefault(p => p.Id == item.Group);
            if (root == null || root.Id != root.Group || string.IsNullOrWhiteSpace(root.Heading) ||
                root.Order > item.Order || (root.Platforms & item.Platforms) != item.Platforms)
                throw new ArgumentException("Missing or incompatible provider group.");
        }
        var active = all.Where(p => (p.Platforms & platform) != 0).OrderBy(p => p.Order).ToArray();
        _enabled = active.ToDictionary(p => p.Id);
        Filters = Array.AsReadOnly(active);
        AddOptions = Array.AsReadOnly(active.OrderBy(p => this[p.Group].Order).ToArray());
    }

    internal static ProviderDescriptor? BuiltIn(AiProvider id)
    {
        foreach (var p in BuiltIns)
            if (p.Id == id) return p;
        return null;
    }
}

internal static class AiProviderNames
{
    internal static string Label(this AiProvider provider) => ProviderRegistry.BuiltIn(provider)?.Label ?? provider.ToString();
}

internal static class ProviderAvailability
{
    public static bool Supports(AiProvider provider) => ProviderRegistry.Default.Supports(provider);
    public static bool Antigravity => Supports(AiProvider.Antigravity);
    public static bool GeminiApi => Supports(AiProvider.GeminiApi);
    public static bool OpenAiApi => Supports(AiProvider.OpenAiApi);
    public static bool AccountFiles => !OperatingSystem.IsMacCatalyst();
}
