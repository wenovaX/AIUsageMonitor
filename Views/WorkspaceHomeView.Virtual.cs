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

    private bool _windowHidden => _viewportPlatform.IsHidden;

    internal void SetWindowHidden(bool hidden) => _viewportPlatform.SetWindowHidden(hidden);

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
        if (!Dispatcher.Dispatch(() =>
        {
            _viewportPending = false;
            UiCallback.Run(UiOperation.Viewport, this, static view => view.RealizeViewport());
        })) _viewportPending = false;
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
            bool entering = false;
            if (!_tiles.TryGetValue(key, out var tile))
            {
                tile = _spareTiles.TryPop(out var spare) ? spare : CreateReusableTile();
                _tiles.Add(key, tile);
                entering = true;
            }
            _viewportPlatform.UpdateTile(tile, entering, slot.InView, _groupByProvider);
            if (!ReferenceEquals(tile.Row, row))
            {
                var account = _viewModel.Find(key.Provider, key.Id) ?? row.Account;
                tile.Update(account, row.Name, row.Quotas, _selected == key, now);
                tile.Row = row;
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
        _viewportPlatform.ConfigureTile(tile);
        return tile;
    }
}
