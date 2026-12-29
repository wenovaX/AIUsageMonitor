using System.Text.Json;

namespace AIUsageMonitor.Services;

// Read metadata without reflection so the same files work under Catalyst trimming.
internal static class ThemeCatalog
{
    internal static Dictionary<string, string> BuiltIn(bool light, bool mac)
    {
        var colors = ReadResource("base", light);
        if (mac)
            foreach (var (role, hex) in ReadResource("mac", light))
                colors[role] = hex;
        return colors;
    }

    private static Dictionary<string, string> ReadResource(string name, bool light)
    {
        using var stream = typeof(ThemeCatalog).Assembly.GetManifestResourceStream(
            $"AIUsageMonitor.Resources.Themes.{name}.json") ?? throw new InvalidDataException($"Missing theme: {name}");
        return Read(stream, light);
    }

    internal static Dictionary<string, string> Read(Stream stream, bool light,
        IReadOnlyDictionary<string, string>? defaults = null)
    {
        using var document = JsonDocument.Parse(stream);
        // JsonDocument defers decoding escaped property names and string values.
        try { return ReadColors(document.RootElement, light, defaults); }
        catch (InvalidOperationException ex)
        {
            throw new InvalidDataException("Invalid theme text.", ex);
        }
    }

    private static Dictionary<string, string> ReadColors(JsonElement root, bool light,
        IReadOnlyDictionary<string, string>? defaults)
    {
        var colors = defaults == null ? new Dictionary<string, string>() : new Dictionary<string, string>(defaults);
        var modes = new HashSet<string>();
        foreach (var mode in ObjectProperties(root))
        {
            if (mode.Name is not ("dark" or "light") || !modes.Add(mode.Name))
                throw new InvalidDataException("Unknown or duplicate theme mode");
            var keys = new HashSet<string>();
            foreach (var role in ObjectProperties(mode.Value))
            {
                if (!keys.Add(role.Name) || (defaults != null && !defaults.ContainsKey(role.Name)))
                    throw new InvalidDataException($"Unknown or duplicate theme role: {role.Name}");
                if (role.Value.ValueKind != JsonValueKind.String || role.Value.GetString() is not { } hex ||
                    hex.Length is not (7 or 9) || hex[0] != '#' || !hex.Skip(1).All(char.IsAsciiHexDigit))
                    throw new InvalidDataException($"Invalid color for {role.Name}");
                if (mode.Name == (light ? "light" : "dark")) colors[role.Name] = hex;
            }
        }
        return colors;
    }

    private static JsonElement.ObjectEnumerator ObjectProperties(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object ? element.EnumerateObject()
            : throw new InvalidDataException("Expected a theme object");
}
