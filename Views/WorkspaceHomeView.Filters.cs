using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private sealed record OverviewRow(ProviderAccount Account, string Name, IReadOnlyList<ProviderQuota> Quotas)
    {
        public bool IsExhausted { get; } = !Account.HasError && WorkspaceGaugeTile.IsAccountExhausted(Account, Quotas);
    }
    private enum ToolbarMenu { None, Filter, Sort, Search }

    private readonly List<FlexLayout> _sectionGrids = [];
    private readonly List<Button> _providerButtons = [];
    private readonly List<Button> _sortButtons = [];
    private ((AiProvider Provider, string Id) Account, bool InExhaustedSection)[] _displayOrder = [];
    private AiProvider? _providerFilter;
    private Button? _attentionFilter;
    private Button? _paidFilter;
    private bool _attentionOnly;
    private bool _paidOnly;
    private bool _groupByProvider = true;
    private bool _renderedGrouping;
    private bool _filtersReady;
    private int _sortIndex;
    private int DefaultSortIndex => _groupByProvider ? 1 : 0;
    private int EffectiveSortIndex => _sortIndex == 0 ? DefaultSortIndex : _sortIndex;
    private ToolbarMenu _openMenu;

    private void InitializeFilters()
    {
        foreach (string key in new[] { "workspace.sort_provider", "workspace.sort_name", "workspace.sort_low_quota",
                     "workspace.sort_reset", "workspace.sort_tier" })
        {
            int index = _sortButtons.Count;
            var item = CreateFilterButton(LocalizationManager.Text(key));
            item.HorizontalOptions = LayoutOptions.Fill;
            item.Clicked += (_, _) =>
            {
                _sortIndex = index;
                DismissViewOptions();
                RefreshFilters();
            };
            _sortButtons.Add(item);
            SortOptions.Children.Add(item);
        }
        AddProviderFilter(null, LocalizationManager.Text("workspace.filter_all"));
        foreach (var provider in Enum.GetValues<AiProvider>())
            AddProviderFilter(provider, provider.ToString());

        _attentionFilter = CreateFilterButton(LocalizationManager.Text("workspace.filter_attention"));
        _attentionFilter.Clicked += (_, _) =>
        {
            _attentionOnly = !_attentionOnly;
            RefreshFilters();
        };
        var divider = new BoxView
        {
            HeightRequest = 1,
            Margin = new Thickness(6, 3)
        };
        divider.SetDynamicResource(BoxView.ColorProperty, "Outline");
        ProviderFilters.Children.Add(divider);
        _paidFilter = CreateFilterButton(LocalizationManager.Text("workspace.filter_paid"));
        _paidFilter.Clicked += (_, _) =>
        {
            _paidOnly = !_paidOnly;
            RefreshFilters();
        };
        ProviderFilters.Children.Add(_paidFilter);
        ProviderFilters.Children.Add(_attentionFilter);
        _filtersReady = true;
        RefreshFilters();
    }

    private void AddProviderFilter(AiProvider? provider, string title)
    {
        var button = CreateFilterButton(title);
        button.CommandParameter = provider;
        button.Clicked += (_, _) =>
        {
            _providerFilter = provider;
            RefreshFilters();
        };
        _providerButtons.Add(button);
        ProviderFilters.Children.Add(button);
    }

    private static Button CreateFilterButton(string title) => new WorkspaceMenuButton
    {
        Text = title,
        Style = (Style)Application.Current!.Resources["WorkspaceMenuButtonStyle"]
    };

    private void RefreshFilters()
    {
        UpdateFilterColors();
        UpdateToolbar();
        RenderTiles(resetScroll: true);
    }

    private void UpdateFilterColors()
    {
        foreach (var button in _providerButtons)
        {
            bool selected = Equals(button.CommandParameter, _providerFilter);
            var accent = button.CommandParameter is AiProvider provider ? WorkspaceProviderIdentity.For(provider).ShortArc : null;
            UpdateSelection(button, selected, accent);
        }
        if (_attentionFilter is { } attention)
            UpdateSelection(attention, _attentionOnly, AppPalette.Get("Warning"));
        if (_paidFilter is { } paid)
            UpdateSelection(paid, _paidOnly, AppPalette.Get("Accent"));
        _sortButtons[0].IsVisible = !_groupByProvider;
        for (int index = 0; index < _sortButtons.Count; index++)
            UpdateSelection(_sortButtons[index], index == EffectiveSortIndex, AppPalette.Get("Accent"));
        UpdateSelection(GroupLayoutButton, _groupByProvider, AppPalette.Get("Accent"),
            LocalizationManager.Text("workspace.group_providers"));
    }

    private static void UpdateSelection(Button button, bool active, Color? accent = null, string? label = null)
    {
        button.BackgroundColor = active ? AppPalette.Get("WorkspaceSelection") : Colors.Transparent;
        button.TextColor = active ? accent ?? AppPalette.Get("TextPrimary") : AppPalette.Get(button is WorkspaceMenuButton ? "TextStrong" : "TextSecondary");
        label ??= button.Text;
        SemanticProperties.SetDescription(button, active
            ? LocalizationManager.Format("workspace.selected_filter", label)
            : label);
    }

    private IReadOnlyList<OverviewRow> VisibleRows(DateTimeOffset now)
    {
        string search = AccountSearch.Text?.Trim() ?? "";
        var rows = _accounts
            .Where(account => _providerFilter is null || account.Provider == _providerFilter)
            .Where(account => !_paidOnly || ProviderPlans.IsPaid(account.Tier))
            .Select(account => new OverviewRow(account, DisplayName(account), account.Quotas))
            .Where(row => !_attentionOnly || row.Account.HasError || row.Account.RequiresSubscription ||
                row.IsExhausted || WorkspaceGaugeTile.HasLowQuota(row.Quotas))
            .Where(row => search.Length == 0 ||
                row.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                row.Account.Provider.ToString().Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (!_anonymous && row.Account.DisplayName.Contains(search, StringComparison.CurrentCultureIgnoreCase)));

        var prioritized = rows.OrderBy(row => row.IsExhausted);
        var sorted = EffectiveSortIndex switch
        {
            1 => prioritized.ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => prioritized.ThenBy(MinimumRemaining),
            3 => prioritized.ThenBy(row => NextReset(row, now)),
            4 => prioritized.ThenByDescending(row => row.Account.Tier)
                .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => prioritized.ThenBy(row => row.Account.Provider)
        };
        return sorted.ThenBy(row => row.Account.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(row => row.Account.Id, StringComparer.Ordinal)
            .ToArray();
    }

    private static double MinimumRemaining(OverviewRow row) =>
        row.Account.HasError ? double.PositiveInfinity : row.Quotas
            .Where(quota => quota.Limit > 0)
            .Select(quota => Math.Clamp((quota.Limit - quota.Used) / quota.Limit, 0, 1))
            .DefaultIfEmpty(double.PositiveInfinity)
            .Min();

    private static DateTimeOffset NextReset(OverviewRow row, DateTimeOffset now) =>
        row.Account.HasError ? DateTimeOffset.MaxValue : row.Quotas
            .Where(quota => quota.ResetsAt > now)
            .Select(quota => quota.ResetsAt!.Value)
            .DefaultIfEmpty(DateTimeOffset.MaxValue)
            .Min();

    private void AttachVisibleTiles(IReadOnlyList<OverviewRow> rows)
    {
        var ordered = _groupByProvider
            ? rows.OrderBy(row => row.IsExhausted).ThenBy(row => row.IsExhausted ? 0 : (int)row.Account.Provider).ToArray()
            : rows;
        var keys = ordered.Select(row => (Key(row.Account), _groupByProvider && row.IsExhausted)).ToArray();
        if (_renderedGrouping == _groupByProvider && _displayOrder.SequenceEqual(keys))
            return;

        foreach (var grid in _sectionGrids)
            grid.Children.Clear();
        _sectionGrids.Clear();
        AccountSections.Children.Clear();
        ServiceJumpButtons.Children.Clear();

        if (_groupByProvider)
        {
            foreach (var group in ordered.GroupBy(row => row.IsExhausted ? (AiProvider?)null : row.Account.Provider))
                AttachSection(group.Key, group.ToArray());
        }
        else if (ordered.Count > 0)
        {
            AttachSection(null, ordered);
        }
        _displayOrder = keys;
        _renderedGrouping = _groupByProvider;
        UpdateServiceJumpRail();
    }

    private void AttachSection(AiProvider? provider, IReadOnlyList<OverviewRow> rows)
    {
        var grid = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var row in rows)
            grid.Children.Add(_tiles[Key(row.Account)]);
        _sectionGrids.Add(grid);

        if (!_groupByProvider)
        {
            AccountSections.Children.Add(grid);
            return;
        }

        var identity = provider is { } service ? WorkspaceProviderIdentity.For(service) : null;
        string sectionName = provider?.ToString() ?? LocalizationManager.Text("workspace.quota_exhausted");
        string mark = identity?.Mark ?? "↓";
        string accentKey = identity?.AccentKey ?? "Danger";
        var title = new Label
        {
            Text = $"{mark}  {sectionName}",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            VerticalTextAlignment = TextAlignment.Center
        };
        var count = new Label
        {
            Text = LocalizationManager.Format("workspace.result_count", rows.Count),
            FontSize = 11,
            VerticalTextAlignment = TextAlignment.Center
        };
        var header = new Grid
        {
            ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) },
            ColumnSpacing = 9,
            Margin = new Thickness(5, 0, 7, 0)
        };
        title.SetDynamicResource(Label.TextColorProperty, accentKey);
        count.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
        var divider = new BoxView { HeightRequest = 1, VerticalOptions = LayoutOptions.Center };
        divider.SetDynamicResource(BoxView.ColorProperty, "Outline");
        header.Add(title);
        header.Add(divider, 1);
        header.Add(count, 2);
        var section = new VerticalStackLayout { Spacing = 5, Children = { header, grid } };
        AccountSections.Children.Add(section);
        AddSectionJumpButton(sectionName, mark, accentKey, section);
    }

    private void OnSearchChanged(object? sender, TextChangedEventArgs e)
    {
        if (_filtersReady)
        {
            UpdateToolbar();
            RenderTiles(resetScroll: true);
        }
    }

    private void OnGroupLayoutClicked(object? sender, EventArgs e)
    {
        (BindingContext as MainPage)?.DismissAccountMenu(restoreFocus: false);
        _groupByProvider = !_groupByProvider;
        RefreshFilters();
    }

    private void UpdateToolbar()
    {
        int filterCount = (_providerFilter.HasValue ? 1 : 0) + (_attentionOnly ? 1 : 0) + (_paidOnly ? 1 : 0);
        FilterMenuButton.Text = filterCount > 0
            ? LocalizationManager.Format("workspace.filter_menu_active", filterCount)
            : LocalizationManager.Text("workspace.filter_menu");
        UpdateSelection(FilterMenuButton, _openMenu == ToolbarMenu.Filter || filterCount > 0);
        UpdateSelection(SortMenuButton, _openMenu == ToolbarMenu.Sort || EffectiveSortIndex != DefaultSortIndex);
        ToolTipProperties.SetText(SortMenuButton, _sortButtons[EffectiveSortIndex].Text);
        bool searchActive = !string.IsNullOrWhiteSpace(AccountSearch.Text);
        UpdateSelection(SearchMenuButton, _openMenu == ToolbarMenu.Search || searchActive);
        ClearSearch.IsVisible = searchActive;
    }

    private void OnFilterMenuClicked(object? sender, EventArgs e) => ToggleMenu(ToolbarMenu.Filter);
    private void OnSortMenuClicked(object? sender, EventArgs e) => ToggleMenu(ToolbarMenu.Sort);
    private void OnSearchMenuClicked(object? sender, EventArgs e) => ToggleMenu(ToolbarMenu.Search);
    private void OnAccountMenuClicked(object? sender, EventArgs e) =>
        (BindingContext as MainPage)?.OnAccountMenuClicked(sender, e);

    private void ToggleMenu(ToolbarMenu menu)
    {
        DismissCardMenu(restoreFocus: false);
        (BindingContext as MainPage)?.DismissAccountMenu(restoreFocus: false);
        if (_openMenu == menu)
        {
            DismissViewOptions();
            return;
        }

        AccountSearch.Unfocus();
        _openMenu = menu;
        ProviderFilters.IsVisible = menu == ToolbarMenu.Filter;
        SortOptions.IsVisible = menu == ToolbarMenu.Sort;
        SearchOptions.IsVisible = menu == ToolbarMenu.Search;
        ViewOptionsPopup.WidthRequest = menu == ToolbarMenu.Search ? 320 : 186;
        var anchor = MenuButton(menu);
        ViewOptionsPopup.Margin = new Thickness(0, 0, Math.Max(0, ToolbarButtons.Width - anchor.X - anchor.Width), 0);
        ViewOptionsOverlay.IsVisible = true;
        ViewOptionsPopup.Reveal(fromRight: menu == ToolbarMenu.Search);
        UpdateToolbar();
        Dispatcher.Dispatch(() =>
        {
            if (_openMenu != menu)
                return;

            var focusTarget = menu switch
            {
                ToolbarMenu.Search => (VisualElement)AccountSearch,
                ToolbarMenu.Sort => _sortButtons[EffectiveSortIndex],
                _ => _providerButtons.First(button => Equals(button.CommandParameter, _providerFilter))
            };
            focusTarget.Focus();
        });
    }

    private void OnViewOptionsBackdropTapped(object? sender, TappedEventArgs e) => DismissViewOptions();
    private void OnSearchCompleted(object? sender, EventArgs e) => DismissViewOptions();
    private void OnClearSearchClicked(object? sender, EventArgs e)
    {
        AccountSearch.Text = "";
        AccountSearch.Focus();
    }

    internal bool DismissViewOptions(bool restoreFocus = true)
    {
        if (_openMenu == ToolbarMenu.None)
            return false;

        var previous = _openMenu;
        _openMenu = ToolbarMenu.None;
        AccountSearch.Unfocus();
        ViewOptionsPopup.CancelAnimations();
        ViewOptionsOverlay.IsVisible = false;
        UpdateToolbar();
        if (restoreFocus)
            MenuButton(previous).Focus();
        return true;
    }

#if WINDOWS
    internal void DismissPopupsOutside(Microsoft.UI.Xaml.UIElement? source)
    {
        if (_openMenu != ToolbarMenu.None && !MainPage.IsNativeDescendant(source, ViewOptionsPopup) &&
            !MainPage.IsNativeDescendant(source, MenuButton(_openMenu)))
            DismissViewOptions(restoreFocus: false);
        if (_cardMenuAccount.HasValue && !MainPage.IsNativeDescendant(source, CardMenu))
            DismissCardMenu(restoreFocus: false);
    }
#endif

    private Button MenuButton(ToolbarMenu menu) => menu switch
    {
        ToolbarMenu.Filter => FilterMenuButton,
        ToolbarMenu.Sort => SortMenuButton,
        _ => SearchMenuButton
    };

}
