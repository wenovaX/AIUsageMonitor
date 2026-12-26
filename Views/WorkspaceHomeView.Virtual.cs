using AIUsageMonitor.Services;
using AccountKey = (AIUsageMonitor.Services.AiProvider Provider, string Id);
using static AIUsageMonitor.Views.CardMetrics;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private sealed record Section(AbsoluteLayout Grid, AccountKey[] Keys, AiProvider? Provider);
    private readonly List<Section> _sections = [];
    private readonly Dictionary<AccountKey, WorkspaceOverviewRow> _rows = [];
    private readonly Dictionary<AccountKey, (AbsoluteLayout Grid, Rect Bounds, bool InView)> _viewport = [];
    private readonly Stack<WorkspaceGaugeTile> _spareTiles = [];
    private bool _viewportPending;
#if MACCATALYST
    private bool _windowHidden;

    internal void SetWindowHidden(bool hidden)
    {
        _windowHidden = hidden;
        if (hidden)
        {
            _searchTimer.Stop();
            _resetCueTimer.Stop();
            _spareTiles.Clear();
            _viewport.Clear();
            foreach (var tile in _tiles.Values) tile.SuspendDrawing();
            return;
        }

        foreach (var tile in _tiles.Values) tile.ResumeDrawing();
        ResumeTimers();
    }

#else
    private WorkspaceGaugeTile.GaugeClock? _clock;
    private bool _trayHidden;
    private bool _windowHidden => !IsLoaded || _trayHidden;

    internal void SetWindowHidden(bool hidden)
    {
        if (hidden == _trayHidden) return;
        _trayHidden = hidden;

        if (hidden)
        {
            foreach (var tile in _tiles.Values) tile.SetMotionPaused(true);
            _searchTimer.Stop();
            _resetCueTimer.Stop();
            return;
        }
        ResumeTimers();
        QueueViewportUpdate();
    }
#endif

    private void UpdateVirtualRows(IReadOnlyList<WorkspaceOverviewRow> rows)
    {
        _rows.Clear();
        foreach (var row in rows) _rows.Add(Key(row.Account), row);
        AttachVisibleTiles(rows);
        RealizeViewport();
    }

    // Reordering limits after a refresh must not unload cards that are still on
    // screen: unloading would cancel their queued/running/completed transitions.
    private bool TryReorderSections(IReadOnlyList<WorkspaceOverviewRow> rows)
    {
        if (_renderedGrouping != _groupByProvider || rows.Count != _displayOrder.Length) return false;
        for (int i = 0; i < _sections.Count; i++)
        {
            var section = _sections[i];
            var group = section.Provider is { } provider
                ? CombineServiceRows(provider, rows.Where(row => SectionProvider(row) == provider).ToArray())
                : rows;
            if (group.Count != section.Keys.Length) return false;
            for (int j = 0; j < group.Count; j++) section.Keys[j] = Key(group[j].Account);
        }
        return true;
    }

    private void ClearVirtualSections()
    {
        foreach (var section in _sections)
        {
            section.Grid.SizeChanged -= SectionSizeChanged;
            section.Grid.Children.Clear();
        }
        _sections.Clear();
    }

    private AbsoluteLayout CreateTileGrid(IReadOnlyList<WorkspaceOverviewRow> rows)
    {
        var grid = new AbsoluteLayout();
        grid.SizeChanged += SectionSizeChanged;
        _sections.Add(new(grid, rows.Select(row => Key(row.Account)).ToArray(), _groupByProvider ? SectionProvider(rows[0]) : null));
        return grid;
    }

    private void SectionSizeChanged(object? sender, EventArgs args) => QueueViewportUpdate();

    private void QueueViewportUpdate()
    {
        if (_viewportPending || _windowHidden) return;
        _viewportPending = true;
        Dispatcher.Dispatch(() =>
        {
            _viewportPending = false;
            RealizeViewport();
        });
    }

    private void RealizeViewport()
    {
        if (_windowHidden) return;
        double width = AccountScroll.Width - AccountSections.Padding.HorizontalThickness;
        if ((width <= 0 || AccountScroll.Height <= 0) && _sections.Count != 0) return;
        _viewport.Clear();
        // Reserve the full height, but instantiate only the visible rows and one
        // extra row on either side. Headers stay mounted for service shortcuts.
        int columns = Math.Max(1, (int)(width / PitchX));
        double scroll = Math.Max(0, AccountScroll.ScrollY);
        foreach (var (grid, keys, _) in _sections)
        {
            int lines = (keys.Length + columns - 1) / columns;
            // FlexLayout measured each margin twice between cells, then spread
            // the last margin across all rows. Match its original positions.
            double height = lines * PitchY - Spacing;
            double stride = height / lines;
            if (grid.HeightRequest != height) grid.HeightRequest = height;
            if (grid.Width <= 0 || grid.Parent == null) continue; // SizeChanged follows the first layout.
            double top = grid.Y - Spacing / 2d + (grid.Parent == AccountSections ? 0 : ((VisualElement)grid.Parent).Y);
            int first = Math.Max(0, (int)Math.Floor((scroll - top) / stride) - 1);
            int end = Math.Min(lines, (int)Math.Ceiling((scroll + AccountScroll.Height - top) / stride) + 1);
            for (int i = first * columns; i < Math.Min(keys.Length, end * columns); i++)
            {
                double y = i / columns * stride;
                bool visible = top + y < scroll + AccountScroll.Height && top + y + CardMetrics.Height + Spacing > scroll;
                _viewport.Add(keys[i], (grid, new Rect(i % columns * PitchX, y - Spacing / 2d,
                    CardMetrics.Width + Spacing, CardMetrics.Height + Spacing), visible));
            }
        }

        foreach (var (key, tile) in _tiles)
        {
            if (_viewport.ContainsKey(key)) continue;
            _tiles.Remove(key);
            if (tile.Parent is AbsoluteLayout parent) parent.Children.Remove(tile);
            tile.Recycle();
            _spareTiles.Push(tile);
        }

        var now = DateTimeOffset.Now;
        foreach (var (key, slot) in _viewport)
        {
            var row = _rows[key];
            if (!_tiles.TryGetValue(key, out var tile))
            {
                tile = _spareTiles.TryPop(out var spare) ? spare : CreateReusableTile();
                _tiles.Add(key, tile);
#if WINDOWS
                tile.ApplyTheme();
#endif
            }
#if WINDOWS
            tile.SetMotionPaused(!slot.InView);
            tile.SetGrouping(_groupByProvider);
#else
            tile.PauseMist(!slot.InView);
#endif
            if (!ReferenceEquals(tile.Row, row))
            {
                tile.Row = row;
                var account = _viewModel.Find(key.Provider, key.Id) ?? row.Account;
                tile.Update(account, row.Name, row.Quotas, _selected == key, now);
            }
            if (AbsoluteLayout.GetLayoutBounds(tile) != slot.Bounds)
                AbsoluteLayout.SetLayoutBounds(tile, slot.Bounds);
            if (tile.Parent == slot.Grid) continue;
            if (tile.Parent is AbsoluteLayout old) old.Children.Remove(tile);
            slot.Grid.Children.Add(tile);
        }
        while (_spareTiles.Count > columns * 2) _spareTiles.Pop();
    }

    private WorkspaceGaugeTile CreateReusableTile()
    {
        WorkspaceGaugeTile? tile = null;
        tile = new WorkspaceGaugeTile(
            () => { if (tile?.Row is { } row) _ = SelectAccountAsync(Key(row.Account)); },
            e => { if (tile?.Row is { } row) OpenCardMenu(Key(row.Account), e.GetPosition(WorkspaceViewport)); });
#if WINDOWS
        tile.Clock = _clock ??= new WorkspaceGaugeTile.GaugeClock(Dispatcher);
#endif
        return tile;
    }
}

internal sealed partial class WorkspaceGaugeTile
{
    internal WorkspaceOverviewRow? Row { get; set; }

#if MACCATALYST
    internal void SuspendDrawing()
    {
        ClearMacHover();
        ClearRefillMarks();
        ClearSelectionBackground();
        if (_refreshPhase != RefreshPhase.Idle || _refreshMessage != null)
        {
            _refreshFeedbackVersion++;
            _refreshPhase = RefreshPhase.Idle;
            _refreshMessage = null;
            Row = null; // Rebind from the live snapshot, including any in-flight job.
            UpdateDescription();
        }
        StopRefreshMotion();
        if (_gauge.Handler?.PlatformView is UIKit.UIView gauge) gauge.Layer.Contents = null;
        if (_mistView.Handler?.PlatformView is UIKit.UIView mist) mist.Layer.Contents = null;
    }

    internal void ResumeDrawing()
    {
        _gauge.Invalidate();
        if (_selected) UpdateSelectionBackground();
    }

#endif
    internal void Recycle()
    {
        // Invalidate delayed check/fade callbacks before binding a different account.
        _refreshFeedbackVersion++;
        _refreshPhase = RefreshPhase.Idle;
#if MACCATALYST
        _refreshMessage = null;
        StopRefreshMotion();
        ClearMacHover();
        ClearSelectionBackground();
        ClearRefillMarks();
#else
        ResetWindowsEffects();
#endif
        _selected = false;
        _account = null;
        _provider = null;
        _quotas = [];
        _frame.Meters = [];
        Row = null;
        _name.Text = _description = "";
        foreach (var label in _resets) label.Text = "";
        foreach (var label in _percentages) label.Text = "";
        _statusText.Text = _planText.Text = "";
        _statusText.IsVisible = false;
        _dueRows = 0;
        if (_resetAction != null) _resetAction.IsVisible = false;
        ToolTipProperties.SetText(_hitArea, "");
        SemanticProperties.SetDescription(_hitArea, "");
    }
}
