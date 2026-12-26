namespace AIUsageMonitor.Views;

#if MACCATALYST
// Changing ContentView.Content detaches the entire native card tree on Catalyst.
// Keep the three cached tabs mounted and lay out only the active one.
public sealed class MainPageTabHost : Grid
{
    public MainPageTabView? Content { get; private set; }

    internal void Prepare(MainPageTabView tab)
    {
        tab.IsVisible = false;
        Children.Add(tab);
    }

    internal void Show(MainPageTabView tab)
    {
        if (ReferenceEquals(Content, tab)) return;
        if (Content is not null) Content.IsVisible = false;
        Content = tab;
        tab.IsVisible = true;
        if (!Children.Contains(tab)) Children.Add(tab);
    }
}
#else
public sealed class MainPageTabHost : ContentView
{
    internal void Show(MainPageTabView tab) => Content = tab;
}
#endif
