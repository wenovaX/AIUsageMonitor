using AIUsageMonitor.Services;
using System.Text;
using System.Text.RegularExpressions;
using AIUsageMonitor.PlatformImplementations;

static void Check(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
}

static double Luminance(string hex)
{
    double Channel(int start)
    {
        double c = Convert.ToInt32(hex.Substring(start, 2), 16) / 255d;
        return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
    }
    return .2126 * Channel(1) + .7152 * Channel(3) + .0722 * Channel(5);
}

foreach (var scale in new[] { 1d, 1.25, 1.5, 2 })
{
    var fit = WindowPlacement.Fit(30, 100, (int)(1130 * scale), (int)(900 * scale), 0, 0, 1280, 752, scale);
    Check(fit.Y == 0 && fit.Height == 752 && fit.X >= 0 && fit.X + fit.Width <= 1280, "Taskbar overlap");
    Check(fit.MinHeight * scale <= fit.Height && fit.MinWidth * scale <= fit.Width, "Impossible DPI minimum");
}
Check(WindowPlacement.Fit(-1000, -120, 990, 710, -1920, 40, 1920, 1040, 1)
    == new WindowPlacement(-1000, 40, 990, 710, 850, 700), "Secondary display origin");
Check(WindowPlacement.Fit(120, 90, 1130, 900, 0, 0, 1920, 1040, 1)
    == new WindowPlacement(120, 90, 1130, 900, 850, 700), "Valid restored size changed");

var root = new DirectoryInfo(AppContext.BaseDirectory);
while (root != null && !File.Exists(Path.Combine(root.FullName, "AIUsageMonitor.csproj"))) root = root.Parent;
if (root == null) throw new DirectoryNotFoundException();
var files = new[] { root.FullName, Path.Combine(root.FullName, "Views"), Path.Combine(root.FullName, "Resources", "Styles") }
    .SelectMany(path => Directory.EnumerateFiles(path, "*.xaml"));
var resources = files.SelectMany(path => Regex.Matches(File.ReadAllText(path), @"DynamicResource (\w+)")
    .Select(m => m.Groups[1].Value)).ToHashSet();

foreach (bool mac in new[] { false, true })
{
    var dark = ThemeCatalog.BuiltIn(false, mac);
    var light = ThemeCatalog.BuiltIn(true, mac);
    Check(dark.Keys.ToHashSet().SetEquals(light.Keys), "Theme role mismatch");
    var registry = new ProviderRegistry(mac ? ProviderPlatform.Mac : ProviderPlatform.Windows);
    foreach (var entry in registry.Filters)
        foreach (var role in new[] { entry.TagKey, entry.AccentKey, entry.SecondaryKey, entry.DrawerKey })
            Check(dark.ContainsKey(role) && light.ContainsKey(role), $"Missing {entry.Label} role {role}");
    Check(resources.IsSubsetOf(dark.Keys), "Missing XAML roles: " + string.Join(", ", resources.Except(dark.Keys)));
    foreach (var palette in new[] { dark, light })
    {
        void Contrast(string fg, string bg, double target = 4.5)
        {
            double a = Luminance(palette[fg]) + .05, b = Luminance(palette[bg]) + .05;
            double ratio = Math.Max(a / b, b / a);
            Check(ratio >= target, $"{fg}/{bg} contrast {ratio:F2} below {target}");
        }
        foreach (string key in palette.Keys.Where(k => k.StartsWith("Plan") && k.EndsWith("Text")))
            Contrast(key, key[..^4] + "Surface");
        foreach (string text in palette.Keys.Where(k => k.StartsWith("Plan") && k.EndsWith("Text")))
        {
            string prefix = text[..^4];
            if (palette.ContainsKey(prefix + "Gleam")) Contrast(text, prefix + "Gleam");
            if (prefix is "PlanUnknown" or "PlanFree") continue;
            foreach (var suffix in new[] { "Short", "Long" })
            {
                Contrast(prefix + suffix, "Canvas");
                Contrast(prefix + suffix, "WorkspaceSelection");
                Contrast(prefix + suffix, "GaugeTrack", 3);
                Contrast(prefix + suffix, "SelectedGaugeTrack", 3);
            }
        }
        foreach (var bg in new[] { "Canvas", "Surface", "CodexDrawer", "AntigravityDrawer", "WorkspaceSelection" })
            foreach (var fg in new[] { "TextPrimary", "TextSecondary", "TextMuted", "GaugeMedium", "GaugeWarning", "Success", "Danger" })
                Contrast(fg, bg);
        Contrast("ActionText", "ActionBackground");
        foreach (var agent in new[] { "CodexLaunch", "AgyLaunch" })
            foreach (var edge in new[] { "Start", "End" })
            {
                Contrast("AgentLaunchText", agent + edge, 6);
                Contrast(agent + "Spark", agent + edge, 4.5);
            }
        foreach (string role in new[] { "GaugeRefillStar", "RefillTealText", "RefillGoldText", "RefillOrangeText" })
            Contrast(role, "Canvas");
        foreach (var band in new[] { "Short", "Long", "Medium", "Warning" })
            Contrast("SelectedGauge" + band, "SelectedGaugeTrack", 3);
    }
    Console.WriteLine($"PASS {(mac ? "Mac" : "Base")} · {dark.Count} roles · {resources.Count} XAML roles · contrast");
}

var defaults = ThemeCatalog.BuiltIn(true, true);
Dictionary<string, string> Read(string json)
{
    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
    return ThemeCatalog.Read(stream, true, defaults);
}
var edited = Read("""{"light":{"Canvas":"#EEF0FF"},"dark":{"TextPrimary":"#FFFFFFFF"}}""");
Check(edited["Canvas"] == "#EEF0FF" && defaults["Canvas"] != edited["Canvas"] &&
      edited["TextPrimary"] == defaults["TextPrimary"], "Override isolation");
foreach (var invalid in new[] { "[]", """{"other":{}}""", """{"dark":{"Typo":"#EEEEEE"}}""",
    """{"light":{"Canvas":"#GGGGGG"}}""", """{"light":{"Canvas":null}}""",
    """{"\uD800":{}}""", """{"dark":{"\uDC00":"#123456"}}""",
    """{"dark":{"TextPrimary":"\uD800"}}""",
    """{"light":{"Canvas":"#EEEEEE","Canvas":"#000000"}}""" })
{
    try { Read(invalid); throw new Exception("Invalid theme accepted"); }
    catch (InvalidDataException) { }
}
Console.WriteLine("PASS partial overrides, unknown roles, duplicate keys, invalid values");
