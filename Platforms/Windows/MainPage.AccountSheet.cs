#if WINDOWS_PROJECTS
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;
using WinXaml = Microsoft.UI.Xaml;
using U = Microsoft.UI.Xaml.Controls;
using Key = Windows.System.VirtualKey;

namespace AIUsageMonitor;

public partial class MainPage
{
    private sealed partial class WindowsProjectSheet
    {
        private static bool UsesCodex(PickerAccount account) =>
            account.Provider == AiProvider.Codex.Label() || account.Provider == AiProvider.OpenAiApi.Label();

        internal async Task<int?> PickAccountAsync(PickerAccount[] accounts)
        {
            var search = Input(T(_anonymous ? "picker.anonymous" : "picker.search"));
            search.CornerRadius = new WinXaml.CornerRadius(9);
            var filters = accounts.Select(a => a.Provider).Distinct().OrderBy(p => p != AiProvider.Codex.Label())
                .Prepend(T("workspace.filter_all")).ToArray();
            int filter = 0;
            var segments = new U.StackPanel
            {
                Orientation = U.Orientation.Horizontal, Background = Brush("Surface"),
                CornerRadius = new WinXaml.CornerRadius(10), Padding = new WinXaml.Thickness(2), Spacing = 1
            };
            Add(filters.Length > 2 ? Pair(search, segments) : search);
            var list = new U.Grid { RowSpacing = CardGap, ColumnSpacing = CardGap };
            int columns = _body.Width >= 510 ? 2 : 1;
            for (int i = 0; i < columns; i++) list.ColumnDefinitions.Add(new());
            var scroll = Scroller(list);
            // Do not let extra space below the input expose a sliver of the next row.
            scroll.MaxHeight = _body.Height - PickerToolbar - CardGap;
            scroll.VerticalAlignment = WinXaml.VerticalAlignment.Top;
            var clear = new U.Button { Content = T("picker.clear"), HorizontalAlignment = WinXaml.HorizontalAlignment.Center };
            var empty = new U.StackPanel
            {
                HorizontalAlignment = WinXaml.HorizontalAlignment.Center, VerticalAlignment = WinXaml.VerticalAlignment.Center,
                Spacing = 10, Children = { Text(T("workspace.no_results")), clear }
            };
            Add(new U.Grid { Children = { scroll, empty } }, fill: true);

            // Keep indexes relative to the original display projection, never the filtered subset.
            int? chosen = null;
            var shown = new List<int>(accounts.Length);
            int cursor = -1;
            void Select(int i)
            {
                if (i < 0 || accounts[i].Busy) return;
                chosen = i;
                _dialog.Hide();
            }
            var cards = accounts.Select((account, index) =>
            {
                var card = AccountCard(account);
                card.Click += (_, _) => Select(index);
                list.Children.Add(card);
                var alias = UsesCodex(account) ? "codex" : "agy";
                var email = _anonymous ? "" : account.Email;
                return (Card: card, Stroke: card.BorderBrush, Search: $"{account.Name} {email} {account.Plan} {account.Provider} {alias}");
            }).ToArray();
            void Highlight(int next)
            {
                if (cursor >= 0)
                {
                    var previous = cards[shown[cursor]];
                    previous.Card.BorderBrush = previous.Stroke;
                }
                cursor = next;
                if (cursor < 0) return;
                var current = cards[shown[cursor]].Card;
                current.BorderBrush = Brush("Accent");
                current.StartBringIntoView(new WinXaml.BringIntoViewOptions { AnimationDesired = CardMotion.Enabled });
            }
            void Filter()
            {
                Highlight(-1);
                shown.Clear();
                var terms = search.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < cards.Length; i++)
                {
                    var (card, _, text) = cards[i];
                    bool show = (filter == 0 || accounts[i].Provider == filters[filter]) &&
                        terms.All(term => text.Contains(term, StringComparison.OrdinalIgnoreCase));
                    card.Visibility = show ? WinXaml.Visibility.Visible : WinXaml.Visibility.Collapsed;
                    if (!show) continue;
                    int row = shown.Count / columns;
                    if (row >= list.RowDefinitions.Count)
                        list.RowDefinitions.Add(new() { Height = WinXaml.GridLength.Auto });
                    U.Grid.SetRow(card, row);
                    U.Grid.SetColumn(card, shown.Count % columns);
                    shown.Add(i);
                }
                var usedRows = (shown.Count + columns - 1) / columns;
                while (list.RowDefinitions.Count > usedRows) list.RowDefinitions.RemoveAt(list.RowDefinitions.Count - 1);
                empty.Visibility = shown.Count > 0 ? WinXaml.Visibility.Collapsed : WinXaml.Visibility.Visible;
                _count.Text = $"{shown.Count} / {cards.Length}";
                scroll.ChangeView(null, 0, null, true);
            }
            void SetFilter(int value)
            {
                filter = value;
                for (int i = 0; i < segments.Children.Count; i++)
                {
                    var option = (U.Button)segments.Children[i];
                    option.Background = Brush(i == filter ? "WorkspaceSelection" : "Surface");
                    option.Foreground = Brush(i == filter ? "TextPrimary" : "TextSecondary");
                    AutomationProperties.SetItemStatus(option, i == filter ? "✓" : "");
                }
                Filter();
            }
            if (filters.Length > 2)
            {
                for (int i = 0; i < filters.Length; i++)
                {
                    int index = i;
                    var option = new U.Button
                    {
                        Content = filters[i], Padding = new WinXaml.Thickness(9, 0, 9, 0), Height = 28,
                        FontSize = 12, BorderThickness = new WinXaml.Thickness(0), CornerRadius = new WinXaml.CornerRadius(8)
                    };
                    option.Click += (_, _) => SetFilter(index);
                    segments.Children.Add(option);
                }
            }
            clear.Click += (_, _) =>
            {
                search.Text = "";
                SetFilter(0);
                search.Focus(WinXaml.FocusState.Programmatic);
            };
            search.TextChanged += (_, _) => Filter();
            void MoveCursor(int direction)
            {
                int next = cursor < 0 && direction < 0 ? shown.Count - 1 : cursor + direction;
                for (; next >= 0 && next < shown.Count; next += direction)
                    if (!accounts[shown[next]].Busy) { Highlight(next); break; }
            }
            bool composing = false;
            search.TextCompositionStarted += (_, _) => composing = true;
            search.TextCompositionEnded += (_, _) => composing = false;
            search.KeyDown += (_, args) =>
            {
                if (composing || shown.Count == 0) return;
                if (args.Key == Key.Enter)
                {
                    if (cursor >= 0 || shown.Count == 1) Select(shown[Math.Max(0, cursor)]);
                    args.Handled = true;
                }
                else if (args.Key is Key.Up or Key.Down)
                {
                    MoveCursor(args.Key == Key.Up ? -1 : 1);
                    args.Handled = true;
                }
            };
            SetFilter(0);
#if DOCUMENTATION_PREVIEW
            _checkSheet = () => CheckAccountsAsync(search, list, scroll, SetFilter, MoveCursor,
                () => cursor < 0 ? -1 : shown[cursor]);
#endif
            _dialog.Opened += (_, _) => search.Focus(WinXaml.FocusState.Programmatic);
            return await WindowsDialogs.TryShowAsync(_dialog) == null ? null : chosen;
        }

        private U.Button AccountCard(PickerAccount account)
        {
            var art = new WindowsAgentArt(UsesCodex(account));
            var surface = new U.StackPanel { Spacing = 3 };
            var plan = new U.Border
            {
                Background = Brush(account.PlanSurface), CornerRadius = new WinXaml.CornerRadius(6),
                Padding = new WinXaml.Thickness(7, 1, 7, 1), Child = Text(account.Plan, account.PlanText, 11, true),
                MaxWidth = 98, Visibility = account.Plan.Length > 0 ? WinXaml.Visibility.Visible : WinXaml.Visibility.Collapsed
            };
            surface.Children.Add(Pair(Leading(art.Badge(24), Text(account.Provider, art.Accent, 12, true)), plan));
            // A valid OAuth reading can coexist with pending first-run CLI login.
            bool linkWithUsage = !account.Busy && (account.LinkOnRun || account.NeedsRepair) &&
                account.Meters.Any(m => m.Fraction >= 0);
            var name = Text(account.Name, "TextPrimary", 15, true);
            surface.Children.Add(linkWithUsage ? Pair(name, Text(account.Status, account.NeedsRepair ? "Warning" : art.Accent, 11, true)) : name);
            var address = _anonymous || account.Email == account.Name ? "" : account.Email;
            var email = Text(address, "TextMuted", 11);
            email.Height = 15;
            surface.Children.Add(email);
            bool statusOnly = !linkWithUsage && account.Status.Length > 0;
            if (statusOnly)
                surface.Children.Add(Text(account.Status, account.Busy || account.NeedsRepair ? "Warning" : art.Accent, 12));
            else
            {
                var meters = new U.Grid { ColumnSpacing = 12 };
                foreach (var meter in account.Meters)
                {
                    var cell = new U.StackPanel { Spacing = 3 };
                    var period = Text(meter.Period, size: 11, bold: true);
                    period.MaxWidth = 42;
                    var labels = Leading(period, Text(meter.Time, "TextMuted", 11));
                    labels.ColumnSpacing = 4;
                    var line = Pair(labels, Text(meter.Remaining, "TextPrimary", 11, true));
                    line.ColumnSpacing = 3;
                    cell.Children.Add(line);
                    var track = new U.Grid { Height = 4, CornerRadius = new WinXaml.CornerRadius(2) };
                    track.Children.Add(new U.ProgressBar
                    {
                        Minimum = 0, Maximum = 1, Value = Math.Max(0, meter.Fraction), Height = 4,
                        Background = Brush("GaugeTrack"), Foreground = Brush(meter.Ink)
                    });
                    // A dot marks an exhausted quota. Missing data uses the unfilled track.
                    if (meter.Fraction >= 0)
                        track.Children.Add(new U.Border
                        {
                            Width = 4, CornerRadius = new WinXaml.CornerRadius(2), Background = Brush(meter.Ink),
                            HorizontalAlignment = WinXaml.HorizontalAlignment.Left
                        });
                    cell.Children.Add(track);
                    U.Grid.SetColumn(cell, meters.ColumnDefinitions.Count);
                    meters.ColumnDefinitions.Add(new());
                    meters.Children.Add(cell);
                }
                surface.Children.Add(meters);
            }
            var details = statusOnly ? "" :
                string.Join(", ", account.Meters.Select(m => $"{m.Period} {m.Time} {m.Remaining}"));
            var caption = string.Join(", ", new[] { account.Provider, account.Name, address, account.Plan, account.Status, details }
                .Where(part => part.Length > 0));
            var card = Row(surface, caption);
            card.Height = AccountHeight;
            card.Background = WindowsAgentArt.Wash(art.Accent, art.Secondary, .12f, .03f);
            card.BorderBrush = WindowsAgentArt.Tint(art.Accent, .24f);
            card.Resources["ButtonBackgroundPointerOver"] = WindowsAgentArt.Wash(art.Accent, art.Secondary, .2f, .08f);
            card.Resources["ButtonBorderBrushPointerOver"] = Brush(art.Accent);
            card.Resources["ButtonBackgroundPressed"] = WindowsAgentArt.Tint(art.Accent, .26f);
            U.ToolTipService.SetToolTip(card, caption);
            card.IsEnabled = !account.Busy;
            return card;
        }
    }
}
#endif
