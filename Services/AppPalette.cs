namespace AIUsageMonitor.Services;

internal static class AppPalette
{
    private static readonly bool Mac = OperatingSystem.IsMacCatalyst();
    private static readonly Dictionary<string, string> Dark = ThemeCatalog.BuiltIn(false, Mac);
    private static readonly Dictionary<string, string> Light = ThemeCatalog.BuiltIn(true, Mac);
    private static Dictionary<string, Color> _activeColors = Parse(Dark);
    internal static bool IsLight { get; private set; }
    internal static bool HasOverrides { get; private set; }
    internal static bool OverrideFailed { get; private set; }
    internal static Color Get(string key) => _activeColors[key];

    private static Dictionary<string, Color> Parse(Dictionary<string, string> roles) =>
        roles.ToDictionary(pair => pair.Key, pair => Color.FromArgb(pair.Value));

    internal static void Apply(Application app, string? themeCode)
    {
        bool light = themeCode == "light";
        var roles = light ? Light : Dark;
        var path = Path.Combine(AppDataPaths.UserDataDirectory, "theme.json");
        OverrideFailed = false;
        HasOverrides = false;
        try
        {
            if (File.Exists(path))
            {
                using var stream = File.OpenRead(path);
                if (stream.Length > 65536) throw new InvalidDataException("Theme exceeds 64 KiB");
                var custom = ThemeCatalog.Read(stream, light, roles);
                HasOverrides = custom.Any(pair => roles[pair.Key] != pair.Value);
                roles = custom;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            OverrideFailed = true;
            Log.Error("Using built-in colors. Could not load theme.json", ex);
        }

        IsLight = light;
        _activeColors = Parse(roles);
        foreach (var (key, color) in _activeColors)
            app.Resources[key] = color;
        app.UserAppTheme = light ? AppTheme.Light : AppTheme.Dark;
    }
}
