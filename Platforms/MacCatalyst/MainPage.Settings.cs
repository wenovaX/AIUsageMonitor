using AIUsageMonitor.Views;
using Microsoft.Maui.Platform;

namespace AIUsageMonitor;

public partial class MainPage
{
    private long _lastMacInput;
    private Action? _deferredTabPreparation;

    private void PrepareIdleTabs()
    {
        // Only one queue owns native preparation. A click can mount any
        // partially prepared tab immediately through the normal Show path.
        string[] tabs = ["Settings",
#if MAC_PERSONAL
            "Projects",
#endif
            "About"];
        int index = 0;
        MainPageTabView? tab = null;
        Queue<View>? pending = null;
        bool scheduled = false;
        var button = SecondaryNavigation.Children.OfType<Button>()
            .First(b => Equals(b.CommandParameter, "Settings"));
        var hover = new PointerGestureRecognizer();
        hover.PointerEntered += OnSettingsEntered;
        button.GestureRecognizers.Add(hover);
        Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(1.5), Start);

        void OnSettingsEntered(object? sender, PointerEventArgs args) => Start();

        void Start()
        {
            if (scheduled || _refresh.Stopping) return;
            scheduled = true;
            hover.PointerEntered -= OnSettingsEntered;
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80), Prepare);
        }

        void Prepare()
        {
            if (_refresh.Stopping || !IsLoaded || Handler?.MauiContext is not { } context) return;
            if (_menuOnly)
            {
                _deferredTabPreparation = Prepare;
                return;
            }
            if (Environment.TickCount64 - _lastMacInput < 100 || _refresh.Operations.Busy || AccountMenuOverlay.IsVisible)
            {
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(100), Prepare);
                return;
            }

            while (index < tabs.Length && _tabContentCache.GetValueOrDefault(tabs[index])?.Parent is not null)
            {
                tab = null;
                pending = null;
                index++;
            }
            if (index == tabs.Length) return;

            if (tab is null)
            {
                tab = GetTabContent(tabs[index]);
                pending = new Queue<View>(TabControls(tab.Content));
            }
            else if (pending!.Count > 0)
            {
                // Build child handlers before their containers. Leave room
                // for input and animation between batches of native controls.
                long start = Environment.TickCount64;
                while (pending.TryDequeue(out var control))
                {
                    control.ToHandler(context);
                    if (Environment.TickCount64 - start >= 6) break;
                }
            }
            else
            {
                TabContentHost.Prepare(tab);
                if (tab is SettingsTabView settings)
                    Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), () =>
                    {
                        if (_menuOnly || _refresh.Stopping || !IsLoaded || settings.IsVisible ||
                            Environment.TickCount64 - _lastMacInput < 100) return;
                        settings.PrepareViewport(TabContentHost.Width, TabContentHost.Height);
                    });
                tab = null;
                pending = null;
                if (++index == tabs.Length) return;
            }
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), Prepare);
        }
    }

    private static IEnumerable<View> TabControls(View? view)
    {
        if (view is null) yield break;
        if (view is Layout layout)
        {
            foreach (var child in layout.Children.OfType<View>())
                foreach (var item in TabControls(child)) yield return item;
        }
        else if (view is IContentView { Content: View content })
        {
            foreach (var item in TabControls(content)) yield return item;
        }
        yield return view;
    }
}
