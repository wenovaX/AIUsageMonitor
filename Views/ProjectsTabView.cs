#if MAC_PERSONAL || WINDOWS_PROJECTS
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using Microsoft.Maui.Controls.Shapes;

namespace AIUsageMonitor.Views;

internal sealed partial class ProjectsTabView : MainPageTabView
{
    internal static readonly (string Mark, string Tone)[] Badges =
        [("✦", "AntigravityAccent"), ("◆", "CodexAccent"), ("●", "AntigravitySecondary"),
         ("▲", "CodexSecondary"), ("♥", "Accent")];
    // Layout uses the Mac design points. WinUI has denser controls and scales again with display DPI.
    private static int Points(int value)
    {
#if WINDOWS_PROJECTS
        return (int)Math.Round(value * .84);
#else
        return value;
#endif
    }

    private readonly MainPage _page;
    private readonly Grid _projectsLayout;
    private readonly View _headerActions;
    private readonly View _emptyState;
    private readonly ScrollView _projectScroll;
    private readonly VerticalStackLayout _list = new() { Spacing = Points(12), Padding = new Thickness(0, Points(6), 0, Points(22)) };
    private readonly Dictionary<Guid, (Project Item, ProjectAccountHistory? Last, View Card)> _cards = [];
    private int _generation;
    private long _renderedRevision = -1;
    private long _validUntil;
    private bool _busy;

    internal ProjectsTabView(MainPage page)
    {
        _page = page;
        var layout = new Grid { Padding = new Thickness(Points(24), Points(22), Points(24), Points(10)), RowSpacing = Points(14),
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)] };
        var header = Columns(GridLength.Star, GridLength.Auto);
        header.MinimumHeightRequest = Points(38);
        header.Add(Text(LocalizationManager.Text("projects.nav"), 25, "TextPrimary", true));
        _headerActions = ProjectActions(centered: false);
        _headerActions.IsVisible = false;
        header.Add(_headerActions, 1);
        layout.Add(header);
#if WINDOWS_PROJECTS
        _projectScroll = new ProjectViewport { Content = _list };
#else
        _projectScroll = new ScrollView { Content = _list };
#endif
        _emptyState = EmptyState();

        var files = ActionButton(LocalizationManager.Text("projects.files") + "  ↗", () => page.WithFeedbackAsync(Task.Run(OpenWorkspaces), "progress.projects"));
        files.HorizontalOptions = LayoutOptions.Start;
        layout.Add(_projectScroll, 0, 1);
        layout.Add(_emptyState, 0, 1);
        layout.Add(files, 0, 2);
        Content = _projectsLayout = layout;
        TabShown += (_, _) => Reload();
        TabHidden += (_, _) => { _generation++; CloseDiscovery(); CloseConversations(); };
    }

#if WINDOWS_PROJECTS
    // The star row owns the viewport. WinUI can round its desired height up
    // when the scrollbar appears, moving the footer by one physical pixel.
    private sealed class ProjectViewport : ScrollView
    {
        protected override Size MeasureOverride(double widthConstraint, double heightConstraint)
        {
            var size = base.MeasureOverride(widthConstraint, heightConstraint);
            return double.IsFinite(heightConstraint) ? new Size(size.Width, 0) : size;
        }
    }
#endif

    private View ProjectActions(bool centered)
    {
        var create = ActionButton("＋ " + LocalizationManager.Text("agent.add"),
            () => _page.ManageProjectAsync(null, "new"), true);
        var quick = ActionButton(LocalizationManager.Text("projects.quick"),
            () => _page.RunProjectAsync(this, null));
        var discover = ActionButton(LocalizationManager.Text("discovery.title"), OpenDiscoveryAsync);
        var actions = new HorizontalStackLayout { Spacing = Points(10), HorizontalOptions = LayoutOptions.Center };
        if (centered)
        {
            create.MinimumHeightRequest = discover.MinimumHeightRequest = quick.MinimumHeightRequest = Points(44);
            create.Padding = discover.Padding = quick.Padding = new Thickness(Points(20), Points(8));
            actions.Margin = new Thickness(0, Points(12), 0, 0);
        }
        actions.Add(centered ? create : quick);
        actions.Add(discover);
        actions.Add(centered ? quick : create);
        return actions;
    }

    private View EmptyState()
    {
        var empty = new VerticalStackLayout { Spacing = Points(12), VerticalOptions = LayoutOptions.Center, IsVisible = false };
        var mark = Text("✦", 40, "AntigravityAccent");
        var heading = Text(LocalizationManager.Text("projects.new"), 21, "TextPrimary", true);
        var intro = Text(LocalizationManager.Text("projects.intro"), 16, "TextSecondary");
        intro.MaxLines = -1;
        intro.LineBreakMode = LineBreakMode.WordWrap;
        foreach (var label in new[] { mark, heading, intro })
        {
            label.HorizontalTextAlignment = TextAlignment.Center;
            empty.Add(label);
        }
        empty.Add(ProjectActions(centered: true));
        return empty;
    }

    private void ShowEmptyState(bool empty)
    {
        _emptyState.IsVisible = empty;
        _headerActions.IsVisible = _projectScroll.IsVisible = !empty;
    }

    private static async Task OpenWorkspaces()
    {
        var root = AgentWorkspace.Root;
        if (new DirectoryInfo(root).LinkTarget != null) throw new IOException();
#if WINDOWS_PROJECTS
        Directory.CreateDirectory(root);
        // Explorer can reuse an existing process and return no new process handle.
        using var explorer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(root)
            { UseShellExecute = true });
        await Task.CompletedTask;
#else
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/open")
            { ArgumentList = { root }, UseShellExecute = false }) ?? throw new IOException();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new IOException();
#endif
    }

    private static Grid Columns(params GridLength[] columns)
    {
        var grid = new Grid { ColumnSpacing = Points(10) };
        foreach (var width in columns) grid.ColumnDefinitions.Add(new(width));
        return grid;
    }

    private static Label Text(string value, int size, string tone, bool bold = false)
    {
        var label = new Label { Text = value, FontSize = Points(size), VerticalOptions = LayoutOptions.Center,
            FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
            MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation };
        label.SetDynamicResource(Label.TextColorProperty, tone);
        return label;
    }

    private Button ActionButton(string title, Func<Task> action, bool primary = false)
    {
        var button = new Button { Text = title, FontSize = Points(14), CornerRadius = Points(11), MinimumHeightRequest = Points(38),
            Padding = new Thickness(Points(13), Points(6)), FontAttributes = FontAttributes.Bold };
        button.SetDynamicResource(BackgroundColorProperty, primary ? "CodexLaunchStart" : "WorkspaceSelection");
        button.SetDynamicResource(Button.TextColorProperty, primary ? "AgentLaunchText" : "TextPrimary");
        button.Clicked += async (_, _) =>
        {
            int visit = _page.ProjectVisit;
            if (_busy || DocumentationPreview.Enabled || !_page.IsProjectVisit(this, visit)) return;
            _busy = true;
            try { await action(); }
            catch (Exception ex)
            {
                Log.Error($"Project action failed ({ex.GetType().Name})");
                if (_page.IsProjectVisit(this, visit)) await _page.DisplayAlertAsync(LocalizationManager.Text("projects.nav"), LocalizationManager.Text("projects.load"), LocalizationManager.Text("common.ok"));
            }
            finally { _busy = false; if (_page.IsProjectVisit(this, visit)) Reload(); }
        };
        return button;
    }

    internal void InvalidateCards()
    {
        ++_generation;
        CloseDiscovery();
        CloseConversations();
        _renderedRevision = -1;
        // Remove path tooltips immediately, even while the tab is hidden.
        _cards.Clear();
        _list.Clear();
        if (IsVisible && IsLoaded) Reload();
    }

    internal async void Reload()
    {
        if (_discovery != null || _conversations != null) return;
        if (DocumentationPreview.Enabled) { ApplyRows([]); return; }
        long revision = ProjectStore.Revision;
        if (revision == _renderedRevision && Environment.TickCount64 < _validUntil) return;
        int generation = ++_generation;
        int visit = _page.ProjectVisit;
        try
        {
            // Keep the mounted cards while revalidating external storage. Even
            // the synchronous directory checks can stall on a removable disk.
            var rows = await _page.WithFeedbackAsync(Task.Run(async () =>
                (await new ProjectStore().ReadAsync()).OrderedRows()), "progress.projects");
            if (generation != _generation || !_page.IsProjectVisit(this, visit)) return;
            if (revision != ProjectStore.Revision) { Reload(); return; }
            ApplyRows(rows);
            _renderedRevision = revision;
            _validUntil = Environment.TickCount64 + 30_000;
        }
        catch (Exception ex)
        {
            if (generation != _generation || !_page.IsProjectVisit(this, visit)) return;
            _renderedRevision = -1;
            Log.Error($"Project list failed ({ex.GetType().Name})");
            ShowLoadError();
        }
    }

    private void ShowLoadError()
    {
        ShowEmptyState(false);
        _cards.Clear();
        _list.Clear();
        _list.Add(Text(LocalizationManager.Text("projects.load"), 15, "TextSecondary"));
        _list.Add(ActionButton(LocalizationManager.Text("projects.retry"), () => Task.CompletedTask));
    }

    private void ApplyRows((Project Item, ProjectAccountHistory? Last)[] rows)
    {
        ShowEmptyState(rows.Length == 0);
        // Serialized arrays have new identities on every read. Compare their contents
        // so a single launch does not recreate every MAUI handler in the list.
        var ids = rows.Select(r => r.Item.Id).ToHashSet();
        foreach (var id in _cards.Keys.Where(id => !ids.Contains(id)).ToArray())
        {
            _list.Remove(_cards[id].Card);
            _cards.Remove(id);
        }
        if (_cards.Count == 0 && _list.Count > 0) _list.Clear(); // retry after an error
        for (int i = 0; i < rows.Length; i++)
        {
            var (item, last) = rows[i];
            if (!_cards.TryGetValue(item.Id, out var old) ||
                old.Item != item with { AdditionalFolders = old.Item.AdditionalFolders } ||
                !old.Item.AdditionalFolders.SequenceEqual(item.AdditionalFolders) ||
                old.Last?.Owner != last?.Owner || old.Last?.LastLaunchedAt != last?.LastLaunchedAt)
            {
                if (old.Card != null) _list.Remove(old.Card);
                _cards[item.Id] = old = (item, last, Card(item, last));
            }
            else
            {
                if (i < _list.Count && ReferenceEquals(_list[i], old.Card)) continue;
                _list.Remove(old.Card);
            }
            _list.Insert(i, old.Card);
        }
    }

#if DOCUMENTATION_PREVIEW && WINDOWS_PROJECTS
    internal void ShowGuideProjects()
    {
        // Use an in-memory catalog. The folder names are examples, never opened or saved.
        bool ko = LocalizationManager.ActiveLanguage == "ko";
        var catalog = new ProjectCatalog();
        var atlas = catalog.Add("Atlas", @"C:\Example\atlas-web", [@"C:\Example\atlas-api"],
            description: ko ? "여행 지도에 즐겨찾기 추가" : "Add saved places to the travel map", badge: 1);
        var paper = catalog.Add("Paper Plane", @"C:\Example\paper-plane", [],
            description: ko ? "첫 뉴스레터 발행 준비" : "Prepare the first newsletter", badge: 0);
        var garden = catalog.Add("Pocket Garden", @"C:\Example\garden-app", [],
            description: ko ? "물 주기 알림 만들기" : "Build watering reminders", badge: 2);
        var sketchbook = catalog.Add("Sketchbook", null, [],
            description: ko ? "다음 주에 시도할 아이디어" : "Ideas to try next week", badge: 3);
        var now = DateTimeOffset.Now;
        ProjectAccountHistory Recent(Project project, AiProvider provider, int hours) =>
            new(project.Id, new(provider, Guid.NewGuid()), now.AddHours(-hours), 1, 1, null);
        ApplyRows([
            (atlas with { IsFavorite = true }, Recent(atlas, AiProvider.Codex, 1)),
            (paper, Recent(paper, AiProvider.Antigravity, 3)),
            (garden, Recent(garden, AiProvider.Codex, 24)),
            (sketchbook, null)
        ]);
    }

    internal async Task CheckLayoutAsync(Microsoft.UI.Xaml.FrameworkElement root)
    {
        var catalog = new ProjectCatalog();
        var first = catalog.Add("Atlas", @"C:\Example\Atlas", [], description: "Workspace", badge: 1);
        var next = catalog.Add("Studio", null, [], badge: 3);
        catalog.Favorite(first.Id, true);
        ApplyRows([]);
        await Task.Delay(300);
        var layout = (Grid)Content!;
        var title = (Label)((Grid)layout[0])[0];
        var files = (Button)layout[3];
        Windows.Foundation.Point Position(View view) =>
            ((Microsoft.UI.Xaml.FrameworkElement)view.Handler!.PlatformView!).TransformToVisual(root).TransformPoint(default);
        var origin = (Position(title), Position(files));
        var center = (HorizontalStackLayout)((VerticalStackLayout)_emptyState)[3];
        void Check(bool empty)
        {
            var visible = empty ? center : (HorizontalStackLayout)_headerActions;
            var create = (Button)visible[empty ? 0 : 2];
            var quick = (Button)visible[empty ? 2 : 0];
            var discover = (Button)visible[1];
            if (_headerActions.IsVisible == empty || _emptyState.IsVisible != empty ||
                _projectScroll.IsVisible == empty || !visible.IsVisible || visible.Count != 3 ||
                !discover.IsEnabled || discover.Text != LocalizationManager.Text("discovery.title") ||
                !create.IsEnabled || !quick.IsEnabled || create.Text != "＋ " + LocalizationManager.Text("agent.add") ||
                quick.Text != LocalizationManager.Text("projects.quick") || visible.Width <= 0 ||
                visible.X < -1 || visible.Bounds.Right > ((View)visible.Parent!).Width + 1 ||
                create.Height < Points(empty ? 44 : 38) - 1 || quick.Height < Points(empty ? 44 : 38) - 1 ||
                (empty && Math.Abs(center.Bounds.Center.X - _emptyState.Width / 2) > 1) ||
                !origin.Equals((Position(title), Position(files))) || !empty && _projectScroll.Height <= 0)
                throw new InvalidOperationException("Project entry actions moved or clipped.");
        }
        Check(true);
        await DocumentationPreview.CaptureAsync(root, "Projects-Empty");
        await CheckDiscoveryLayoutAsync(root);
        ApplyRows(catalog.OrderedRows().Take(1).ToArray());
        await Task.Delay(300);
        Check(false);
        var initial = _headerActions.Bounds;
        var card = _cards[first.Id].Card;
        if (card.Width <= 0 || card.Bounds.Right > Width)
            throw new InvalidOperationException("Project card clipped.");
        await CheckConversationLayoutAsync(root, first);
        for (int i = 0; i < 12; i++) catalog.Add($"Sample {i}", null, [], badge: i % Badges.Length);
        catalog.RecordLaunch(next.Id, new(AiProvider.Codex, Guid.NewGuid()), null);
        ApplyRows(catalog.OrderedRows());
        await Task.Delay(300);
        Check(false);
        if (_headerActions.Bounds != initial || !ReferenceEquals(card, _cards[first.Id].Card) || _list.Count != 14)
            throw new InvalidOperationException("Project reuse or actions changed.");
        await DocumentationPreview.CaptureAsync(root, "Projects");
        if (_projectScroll.ContentSize.Height <= _projectScroll.Height)
            throw new InvalidOperationException("Project list lost scrolling.");
        await _projectScroll.ScrollToAsync(0, _projectScroll.ContentSize.Height - _projectScroll.Height, false);
        await Task.Delay(180);
        Check(false);
        if (_projectScroll.ScrollY <= 0) throw new InvalidOperationException("Last project unreachable.");
        ShowLoadError();
        await Task.Delay(180);
        Check(false);
        if (_list.Count != 2 || _list[1] is not Button { IsEnabled: true })
            throw new InvalidOperationException("Project load failure has no retry.");
        await DocumentationPreview.CaptureAsync(root, "Projects-Retry");
        ApplyRows([]);
        await Task.Delay(300);
        Check(true);
        if (Environment.GetCommandLineArgs().Contains("--check-sheets"))
            await MainPage.CheckProjectSheetsAsync(root.XamlRoot);
    }
#endif

    private Border Card(Project item, ProjectAccountHistory? last)
    {
        var (mark, tone) = Badges[item.Badge];
        var grid = Columns(GridLength.Auto, GridLength.Star, GridLength.Auto);
        var symbol = Text(mark, 26, tone, true);
        symbol.HorizontalTextAlignment = TextAlignment.Center;
        var tile = new Border { Content = symbol, WidthRequest = Points(52), HeightRequest = Points(52),
            VerticalOptions = LayoutOptions.Center, StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = Points(16) } };
        tile.SetDynamicResource(BackgroundColorProperty, "WorkspaceSelection");
        grid.Add(tile);
        var lines = new VerticalStackLayout { Spacing = Points(4), VerticalOptions = LayoutOptions.Center, Margin = new Thickness(4,0) };
        lines.Add(Text(item.Name, 18, "TextPrimary", true));
        if (!string.IsNullOrWhiteSpace(item.Description)) lines.Add(Text(item.Description, 14, "TextSecondary"));
        string folder = item.RootPath == null ? LocalizationManager.Text("projects.empty") : System.IO.Path.GetFileName(item.RootPath);
        if (folder.Length == 0) folder = "/";
        if (item.AdditionalFolders.Length > 0) folder += "  ·  " + LocalizationManager.Format("projects.more", item.AdditionalFolders.Length);
        var path = Text(folder, 14, tone);
        if (!_page.IsAnonymousMode && item.RootPath != null) ToolTipProperties.SetText(path, item.RootPath);
        lines.Add(path);
        string usage = last == null ? LocalizationManager.Text("projects.unused") : last.Owner.Provider.Label() +
            (last.LastLaunchedAt is { } time ? "  ·  " + time.ToLocalTime().ToString("g") : "");
        lines.Add(Text(usage, 13, "TextMuted"));
        grid.Add(lines, 1);
        var actions = new HorizontalStackLayout { Spacing = Points(7), VerticalOptions = LayoutOptions.Center };
        var favorite = ActionButton(item.IsFavorite ? "★" : "☆", () => _page.ManageProjectAsync(item, "favorite"));
        SemanticProperties.SetDescription(favorite, LocalizationManager.Text("projects.favorite"));
        var more = ActionButton("•••", async () =>
        {
            int visit = _page.ProjectVisit;
            var choice = await _page.DisplayActionSheetAsync(item.Name, LocalizationManager.Text("common.cancel"),
                LocalizationManager.Text("projects.delete"), LocalizationManager.Text("projects.edit"));
            if (!_page.IsProjectVisit(this, visit)) return;
            if (choice == LocalizationManager.Text("projects.edit") || choice == LocalizationManager.Text("projects.delete"))
                await _page.ManageProjectAsync(item, choice == LocalizationManager.Text("projects.edit") ? "edit" : "delete");
        });
        SemanticProperties.SetDescription(more, LocalizationManager.Text("projects.options"));
        actions.Add(favorite); actions.Add(more);
        if (item.RootPath != null)
            actions.Add(ActionButton(LocalizationManager.Text("external_chats.title"), () => OpenConversationsAsync(item)));
        actions.Add(ActionButton("▶  " + LocalizationManager.Text("projects.run"), () => _page.RunProjectAsync(this, item.Id), true));
        grid.Add(actions, 2);
        var card = new Border { Content = grid, Padding = new Thickness(Points(16), Points(15)), StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = Points(19) } };
        var surface = AppPalette.Get("Surface");
        var accent = AppPalette.Get(tone);
        var ratio = item.IsFavorite ? .13f : .065f;
        var tint = new Color(surface.Red + ratio * (accent.Red - surface.Red),
            surface.Green + ratio * (accent.Green - surface.Green), surface.Blue + ratio * (accent.Blue - surface.Blue));
        card.Background = new LinearGradientBrush(new GradientStopCollection
        {
            new(tint, 0), new(surface, .72f)
        }, new Point(0, 0), new Point(1, .65));
        card.Stroke = new SolidColorBrush(item.IsFavorite ? accent.WithAlpha(.43f) : AppPalette.Get("Outline"));
        return card;
    }
}
#endif
