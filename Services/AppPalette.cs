namespace AIUsageMonitor.Services;

internal static class AppPalette
{
    // Each row defines one UI role in the dark and light palettes.
    private static readonly (string Key, string Dark, string Light)[] Roles =
    [
        ("Canvas", "#11151F", "#F6F5F2"),
        ("Surface", "#1B2130", "#FFFFFF"),
        ("SurfaceInset", "#111824", "#F0F2F6"),
        ("TextPrimary", "#F3F0EA", "#202B3A"),
        ("TextStrong", "#E4E9F2", "#283649"),
        ("TextAction", "#C9D2E1", "#34465E"),
        ("TextSecondary", "#B2BDD1", "#4D5B6B"),
        ("TextMuted", "#8997AD", "#5C697B"),
        ("OutlineStrong", "#4D5A72", "#A2AFBF"),
        ("Outline", "#394356", "#D4DCE4"),
        ("Accent", "#A4C3F1", "#315D99"),
        ("Info", "#7DD3FC", "#176084"),
        ("Success", "#8FE1CE", "#176B5D"),
        ("Danger", "#FB7185", "#AD3150"),
        ("Warning", "#EFC68E", "#805017"),
        ("WorkspaceRail", "#0E131E", "#EFEEE9"),
        ("WorkspaceSelection", "#263449", "#E1E9F4"),
        ("WorkspaceResetSoon", "#99E2EC", "#206577"),
        ("ActionBackground", "#A4C3F1", "#315D99"),
        ("ActionText", "#142238", "#FFFFFF"),
        ("ActionHover", "#C1D7F8", "#264E89"),
        ("ActionPressed", "#89AADF", "#1D3E70"),
        ("PopupSurface", "#1B2332", "#FFFFFF"),
        ("PopupStroke", "#344159", "#C4CEDC"),
        ("DrawerStart", "#263349", "#E6EDF7"),
        ("DrawerMiddle", "#1B2130", "#FDFDFE"),
        ("DrawerEnd", "#171D2A", "#F8FAFC"),
        ("GaugeTrack", "#394761", "#CDD6E0"),
        ("GaugeExhaustedTrack", "#784255", "#D89AAC"),
        ("GaugeWarning", "#F3BE77", "#88521B"),
        ("GaugeMedium", "#A4ACC6", "#526784"),
        ("GaugeFeedback", "#415474", "#CFDDF1"),
        ("RefillSurface", "#233C4E", "#DCEEF0"),
        ("BadgeStatusText", "#11151F", "#692E16"),
        ("BadgeWarningSurface", "#EFC68E", "#F8E5C6"),
        ("BadgeDangerSurface", "#FB7185", "#F9DCE4"),
        ("RefreshOverlay", "#A81B2638", "#C5E6F1F3"),
        ("LoginOverlay", "#CC171F1B", "#E6F6F5F2"),
        ("InfoPanel", "#1A7DD3FC", "#E7EFF7"),
        ("PlanUnknownSurface", "#272E3D", "#ECEFF3"),
        ("PlanUnknownText", "#BBC6D9", "#4E5F73"),
        ("PlanEntrySurface", "#293747", "#E5ECF5"),
        ("PlanEntryText", "#C2D2E6", "#3F5876"),
        ("PlanPaidSurface", "#214239", "#DEEEE7"),
        ("PlanPaidText", "#9EE7CF", "#255F50"),
        ("PlanPremiumSurface", "#4C3824", "#F5E9D7"),
        ("PlanPremiumText", "#F8D39B", "#7B481B"),
        ("PlanOrganizationSurface", "#3E335D", "#EDE6F6"),
        ("PlanOrganizationText", "#DCCBFF", "#5B427F"),
        ("AntigravityTag", "#343469", "#EAE4F6"),
        ("AntigravityAccent", "#C9BAFF", "#624A95"),
        ("AntigravitySecondary", "#8FE1CE", "#237563"),
        ("AntigravityDrawer", "#382D54", "#EEE8F7"),
        ("CodexTag", "#253C54", "#E3EEF9"),
        ("CodexAccent", "#A9C7FF", "#315D99"),
        ("CodexSecondary", "#EBC495", "#92581F"),
        ("CodexDrawer", "#233A58", "#E5EFFB"),
        ("CursorTag", "#384453", "#DFEEED"),
        ("CursorAccent", "#D0DFEB", "#24666B"),
        ("CursorSecondary", "#97C6DD", "#2F6D82"),
        ("CursorDrawer", "#233F45", "#E2F1EE")
    ];

    private static readonly Dictionary<string, Color> DarkColors =
        Roles.ToDictionary(role => role.Key, role => Color.FromArgb(role.Dark));
    private static readonly Dictionary<string, Color> LightColors =
        Roles.ToDictionary(role => role.Key, role => Color.FromArgb(role.Light));
    private static IReadOnlyDictionary<string, Color> _activeColors = DarkColors;

    internal static Color Get(string key) => _activeColors[key];

    internal static void Apply(Application app, string? themeCode)
    {
        bool light = themeCode == "light";
        _activeColors = light ? LightColors : DarkColors;
        foreach (var (key, color) in _activeColors)
            app.Resources[key] = color;
        app.UserAppTheme = light ? AppTheme.Light : AppTheme.Dark;
    }
}
