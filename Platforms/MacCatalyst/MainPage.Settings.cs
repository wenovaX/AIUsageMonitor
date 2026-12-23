using AIUsageMonitor.Views;
using Microsoft.Maui.Platform;

namespace AIUsageMonitor;

public partial class MainPage
{
    private long _lastMacInput;
    private Action? _deferredSettingsPreparation;

    private void EnableLazySettings()
    {
        // Only warm the settings tree on intent. Keyboard activation and a fast
        // click still use the same cached instance through ShowTabContent.
        var button = SecondaryNavigation.Children.OfType<Button>()
            .First(b => Equals(b.CommandParameter, "Settings"));
        var hover = new PointerGestureRecognizer();
        hover.PointerEntered += OnSettingsEntered;
        button.GestureRecognizers.Add(hover);

        void OnSettingsEntered(object? sender, PointerEventArgs args)
        {
            hover.PointerEntered -= OnSettingsEntered;
            if (!_tabContentCache.ContainsKey("Settings")) ScheduleSettingsPreparation();
        }
    }

    private void ScheduleSettingsPreparation()
    {
        SettingsTabView? settings = null;
        Queue<View>? pending = null;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80), Prepare);

        void Prepare()
        {
            if (_isShuttingDown || !IsLoaded || Handler?.MauiContext is not { } context ||
                _tabContentCache.GetValueOrDefault("Settings")?.Parent is not null) return;
            if (_menuOnly)
            {
                _deferredSettingsPreparation = Prepare;
                return;
            }
            if (Environment.TickCount64 - _lastMacInput < 100 || _loginCts != null ||
                _isBrowserLoginPromptOpen || AccountMenuOverlay.IsVisible)
            {
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(100), Prepare);
                return;
            }

            if (settings is null)
            {
                settings = (SettingsTabView)GetTabContent("Settings");
                pending = new Queue<View>(SettingsControls(settings.Content));
            }
            else if (pending!.Count > 0)
            {
                // Build child handlers before their containers so a single layout
                // doesn't synchronously create every native control on one frame.
                long start = Environment.TickCount64;
                while (pending.TryDequeue(out var control))
                {
                    control.ToHandler(context);
                    if (Environment.TickCount64 - start >= 6) break;
                }
            }
            else
            {
                TabContentHost.Prepare(settings);
                return;
            }
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), Prepare);
        }
    }

    private static IEnumerable<View> SettingsControls(View? view)
    {
        if (view is null) yield break;
        if (view is Layout layout)
        {
            foreach (var child in layout.Children.OfType<View>())
                foreach (var item in SettingsControls(child)) yield return item;
        }
        else if (view is IContentView { Content: View content })
        {
            foreach (var item in SettingsControls(content)) yield return item;
        }
        yield return view;
    }
}
