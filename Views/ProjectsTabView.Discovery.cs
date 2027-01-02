#if MAC_PERSONAL || WINDOWS_PROJECTS
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using Microsoft.Maui.Controls.Shapes;

namespace AIUsageMonitor.Views;

internal sealed partial class ProjectsTabView
{
    private FolderBrowser? _discovery;

    private async Task OpenDiscoveryAsync()
    {
        if (_page.IsAnonymousMode)
        {
            await _page.DisplayAlertAsync(LocalizationManager.Text("discovery.title"),
                LocalizationManager.Text("discovery.private"), LocalizationManager.Text("common.ok"));
            return;
        }
        ++_generation;
        Content = _discovery = new FolderBrowser(this);
        _discovery.Scan();
    }

    private void CloseDiscovery()
    {
        if (_discovery == null) return;
        _discovery.Cancel();
        _discovery = null;
        Content = _projectsLayout;
    }

    // Lifetime is one visit. No search string, index rows or folder tooltips
    // are retained on a tab change or a switch to anonymous mode.
    private sealed class FolderBrowser : Grid
    {
        private const int PageSize = 24;
        private readonly ProjectsTabView _owner;
        private readonly int _visit;
        private readonly Entry _search = new() { Placeholder = T("discovery.search"), FontSize = Points(15),
            ClearButtonVisibility = ClearButtonVisibility.WhileEditing, IsTextPredictionEnabled = false, IsSpellCheckEnabled = false };
        private readonly Label _status = Text("", 14, "TextSecondary");
        private readonly Label _notice = Text("", 16, "TextSecondary");
        private readonly VerticalStackLayout _rows = new() { Spacing = Points(7), Padding = new Thickness(0, 0, Points(12), 0) };
        private readonly Button _rescan, _next, _previous;
        private readonly Dictionary<WorkspaceSources, Button> _filters = [];
        private readonly ScrollView _viewport;
        private readonly Dictionary<WorkspaceFolder, Border> _visible = [];
        private WorkspaceSources _source;
        private WorkspaceSources? _styledSource;
        private WorkspaceFolder[] _all = [], _matches = [];
        private CancellationTokenSource? _scan;
        private int _offset;

        private static string T(string key) => LocalizationManager.Text(key);
        private bool Active => _owner._discovery == this && !_owner._page.IsAnonymousMode &&
            _owner._page.IsProjectVisit(_owner, _visit);

        internal FolderBrowser(ProjectsTabView owner)
        {
            _owner = owner;
            _visit = owner._page.ProjectVisit;
            Padding = owner._projectsLayout.Padding;
            RowSpacing = Points(12);
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto),
                new(GridLength.Star), new(GridLength.Auto)];
            var header = Columns(GridLength.Auto, GridLength.Star, GridLength.Auto);
            header.Add(Command("‹  " + T("projects.back"), owner.CloseDiscovery));
            header.Add(Text(T("discovery.title"), 22, "TextPrimary", true), 1);
            _rescan = Command(T("discovery.rescan"), Scan);
            header.Add(_rescan, 2);
            this.Add(header);
            this.Add(Text(T("discovery.hint"), 14, "TextSecondary"), 0, 1);

            var toolbar = Columns(GridLength.Star, GridLength.Auto, GridLength.Auto, GridLength.Auto);
            _search.SetDynamicResource(Entry.TextColorProperty, "TextPrimary");
            _search.SetDynamicResource(Entry.PlaceholderColorProperty, "TextSecondary");
            _search.TextChanged += (_, _) => Filter();
            toolbar.Add(_search);
            void AddFilter(WorkspaceSources source, string title)
            {
                var button = Command(title, () => { _source = source; Filter(); });
                _filters.Add(source, button);
                toolbar.Add(button, _filters.Count);
            }
            AddFilter(WorkspaceSources.All, T("workspace.filter_all"));
            AddFilter(WorkspaceSources.Codex, "Codex");
            AddFilter(WorkspaceSources.Antigravity, "Antigravity");
            this.Add(toolbar, 0, 2);
#if WINDOWS_PROJECTS
            _viewport = new ProjectViewport { Content = _rows };
#else
            _viewport = new ScrollView { Content = _rows };
#endif
            this.Add(_viewport, 0, 3);
            _notice.HorizontalTextAlignment = TextAlignment.Center;
            _notice.LineBreakMode = LineBreakMode.WordWrap;
            _notice.MaxLines = 3;
            this.Add(_notice, 0, 3);
            var footer = Columns(GridLength.Star, GridLength.Auto, GridLength.Auto, GridLength.Auto);
            footer.Add(_status);
            _previous = Command("‹", () => ShowPage(_offset - PageSize));
            _next = Command("›", () => ShowPage(_offset + PageSize));
            SemanticProperties.SetDescription(_previous, T("discovery.previous"));
            SemanticProperties.SetDescription(_next, T("discovery.next"));
            footer.Add(_previous, 1);
            footer.Add(_next, 2);
            footer.Add(owner.ActionButton(T("discovery.manual"), () => EditAsync(null)), 3);
            this.Add(footer, 0, 4);
        }

        private Button Command(string label, Action action) =>
            _owner.ActionButton(label, () => { action(); return Task.CompletedTask; });

        internal void Cancel() => _scan?.Cancel();

        internal void Scan()
        {
            if (!Active || _scan != null || DocumentationPreview.Enabled) return;
            _scan = new();
            _rescan.IsEnabled = false;
            _all = [];
            Filter();
            _ = LoadAsync(_scan);
        }

        private async Task LoadAsync(CancellationTokenSource scan)
        {
            try
            {
                var token = scan.Token;
                var folders = await Task.Run(async () =>
                {
                    var catalog = await new ProjectStore().ReadAsync().ConfigureAwait(false);
                    return WorkspaceDiscovery.ForUser().Find(catalog.Projects.Select(p => p.RootPath), Allowed, token);
                }, token);
                if (!Active || token.IsCancellationRequested) return;
                _all = folders;
                _scan = null;
                Filter();
            }
            catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Log.Error($"Project discovery failed ({ex.GetType().Name})");
                if (!Active) return;
                _status.Text = "";
                _notice.Text = T("projects.load");
                _notice.IsVisible = true;
            }
            finally
            {
                _scan = null;
                scan.Dispose();
                if (Active) _rescan.IsEnabled = true;
            }
        }

        private static bool Allowed(string folder)
        {
            try { return WorkspaceDiscovery.Paths.Equals(folder, DesktopTerminal.Project(folder)); }
            catch (CodexCliException) { return false; }
        }

        private async Task EditAsync(string? path)
        {
            if (!Active) return;
            if (path != null)
            {
                bool valid = await _owner._page.WithFeedbackAsync(Task.Run(() => Allowed(path)), "progress.storage");
                if (!Active) return;
                if (!valid)
                {
                    await _owner._page.DisplayAlertAsync(T("discovery.title"), T("errors.terminal_folder"), T("common.ok"));
                    Scan();
                    return;
                }
            }
            if (await _owner._page.ManageProjectAsync(null, "new", path) && Active)
                _owner.CloseDiscovery();
        }

        private void Filter()
        {
            if (_styledSource != _source)
            {
                _styledSource = _source;
                foreach (var (source, button) in _filters)
                {
                    bool active = source == _source;
                    button.SetDynamicResource(BackgroundColorProperty, active ? "CodexLaunchStart" : "WorkspaceSelection");
                    button.SetDynamicResource(Button.TextColorProperty, active ? "AgentLaunchText" : "TextPrimary");
                }
            }
            string query = _search.Text ?? "";
            _matches = _all.Where(folder => folder.Matches(_source, query)).ToArray();
            ShowPage(0);
        }

        private void ShowPage(int offset)
        {
            _offset = offset;
            _previous.IsEnabled = offset > 0;
            _next.IsEnabled = offset + PageSize < _matches.Length;
            _notice.IsVisible = _matches.Length == 0;
            _notice.Text = T(_scan != null ? "discovery.scanning" :
                _all.Length == 0 ? "discovery.empty" : "discovery.noMatch");
            _status.Text = _matches.Length == 0 ? "" : LocalizationManager.Format("discovery.count",
                offset + 1, Math.Min(offset + PageSize, _matches.Length), _matches.Length);
            // Reuse mounted rows as the user types. Keep at most one page of
            // native handlers even for a very large CLI history.
            var page = _matches.AsSpan(offset, Math.Min(PageSize, _matches.Length - offset));
            foreach (var old in _visible.Keys.ToArray())
            {
                if (page.Contains(old)) continue;
                _rows.Remove(_visible[old]);
                _visible.Remove(old);
            }
            for (int i = 0; i < page.Length; i++)
            {
                var folder = page[i];
                if (!_visible.ContainsKey(folder)) _rows.Insert(i, _visible[folder] = Row(folder));
            }
            if (_viewport.ScrollY > 0) _ = _viewport.ScrollToAsync(0, 0, false);
        }

        private Border Row(WorkspaceFolder folder)
        {
            var row = Columns(GridLength.Star, GridLength.Auto, GridLength.Auto);
            var title = new VerticalStackLayout { Spacing = Points(4), VerticalOptions = LayoutOptions.Center };
            title.Add(Text(folder.Name, 17, "TextPrimary", true));
            var path = Text(folder.Path, 14, "TextSecondary");
            ToolTipProperties.SetText(path, folder.Path);
            title.Add(path);
            row.Add(title);
            var metadata = new VerticalStackLayout { Spacing = Points(4), VerticalOptions = LayoutOptions.Center };
            var badges = new HorizontalStackLayout { Spacing = Points(8), HorizontalOptions = LayoutOptions.End };
            if (folder.Sources.HasFlag(WorkspaceSources.Codex)) badges.Add(Text("Codex", 14, "CodexAccent", true));
            if (folder.Sources.HasFlag(WorkspaceSources.Antigravity)) badges.Add(Text("Antigravity", 14, "AntigravityAccent", true));
            metadata.Add(badges);
            var date = Text(folder.UpdatedAt?.ToLocalTime().ToString("g") ?? "", 13, "TextMuted");
            date.HorizontalTextAlignment = TextAlignment.End;
            metadata.Add(date);
            row.Add(metadata, 1);
            row.Add(_owner.ActionButton(T("discovery.select"), () => EditAsync(folder.Path)), 2);
            var card = new Border { Content = row, Padding = new Thickness(Points(16), Points(12)), StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = Points(14) } };
            card.SetDynamicResource(BackgroundColorProperty, "Surface");
            return card;
        }

#if DOCUMENTATION_PREVIEW && WINDOWS_PROJECTS
        internal async Task CheckAsync(Microsoft.UI.Xaml.FrameworkElement root)
        {
            Windows.Foundation.Point Position(View view) =>
                ((Microsoft.UI.Xaml.FrameworkElement)view.Handler!.PlatformView!).TransformToVisual(root).TransformPoint(default);
            Filter();
            await Task.Delay(240);
            var anchor = (Position(_search), Position(_rescan), Position(_next));
            _all = Enumerable.Range(1, 30).Select(i => new WorkspaceFolder($@"C:\Example\Studio\Atlas-{i:D2}",
                (WorkspaceSources)(1 + i % 3), DateTimeOffset.Now.AddHours(-i))).ToArray();
            Filter();
            await Task.Delay(320);
            if (!_next.IsEnabled || _previous.IsEnabled || _rows.Count != PageSize || _search.Width < 90 ||
                ((View)_rows[0]).Bounds.Right > _viewport.Width + 1 || anchor != (Position(_search), Position(_rescan), Position(_next)))
                throw new InvalidOperationException("Discovery list moved or clipped.");
            await DocumentationPreview.CaptureAsync(root, "Projects-Import");
            var first = _rows[0];
            _search.Text = "Atlas-01";
            if (_rows.Count != 1 || !ReferenceEquals(first, _rows[0]))
                throw new InvalidOperationException("Discovery recreated an unchanged result.");
            _search.Text = "";
            _source = WorkspaceSources.Codex;
            Filter();
            if (_rows.Count != 20 || _next.IsEnabled || _matches.Any(x => !x.Sources.HasFlag(WorkspaceSources.Codex)))
                throw new InvalidOperationException("Discovery filter lost a shared folder.");
            _source = WorkspaceSources.All;
            Filter();
            ShowPage(PageSize);
            if (_rows.Count != 6 || _next.IsEnabled || !_previous.IsEnabled) throw new InvalidOperationException("Discovery paging failed.");
            _search.Text = "missing";
            await Task.Delay(200);
            if (_rows.Count != 0 || !_notice.IsVisible || anchor != (Position(_search), Position(_rescan), Position(_next)))
                throw new InvalidOperationException("Discovery search moved or failed.");
        }
#endif
    }

#if DOCUMENTATION_PREVIEW && WINDOWS_PROJECTS
    private async Task CheckDiscoveryLayoutAsync(Microsoft.UI.Xaml.FrameworkElement root)
    {
        ++_generation;
        Content = _discovery = new FolderBrowser(this);
        await _discovery.CheckAsync(root);
        CloseDiscovery();
        await Task.Delay(280);
    }
#endif
}
#endif
