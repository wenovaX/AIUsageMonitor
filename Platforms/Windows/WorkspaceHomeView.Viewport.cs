using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.PlatformImplementations;
using Microsoft.UI.Windowing;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private WorkspaceGaugeTile.GaugeClock? _clock;

    private sealed class WorkspaceViewportPlatform(WorkspaceHomeView view) : IWorkspaceViewport
    {
        private AppWindow? _window;
        private bool _drawingPaused;
        public bool IsHidden => !view.IsLoaded || _drawingPaused;
        public double ContentHeight => view.AccountScroll.ContentSize.Height - view._detailScrollInset;

        public void Attach()
        {
            view.Loaded += (_, _) => view.QueueViewportUpdate();
            view.AccountSearch.HandlerChanged += (_, _) =>
            {
                if (view.AccountSearch.Handler?.PlatformView is not Microsoft.UI.Xaml.Controls.TextBox box) return;
                box.BorderThickness = new Microsoft.UI.Xaml.Thickness(0);
                box.Padding = new Microsoft.UI.Xaml.Thickness(3, 0, 0, 0);
                box.VerticalContentAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center;
                box.MinHeight = 0;
            };
        }

        public void Show()
        {
            if (view.Window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window native)
            {
                _window = native.AppWindow;
                _window.Changed += OnWindowChanged;
                SetWindowHidden(!_window.IsVisible);
            }
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                CardMotion.Settings.AnimationsEnabledChanged += view.OnMotionChanged;
            else
                WindowsController.ClientAnimationChanged += view.OnMotionChanged;
        }

        public void Hide()
        {
            if (_window != null) _window.Changed -= OnWindowChanged;
            _window = null;
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                CardMotion.Settings.AnimationsEnabledChanged -= view.OnMotionChanged;
            else
                WindowsController.ClientAnimationChanged -= view.OnMotionChanged;
        }

        private void OnWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
        {
            // Minimization can leave IsVisible true. Only pause rendering here, as
            // refresh scheduling belongs to the explicit tray hide/show path.
            if (sender == _window && (args.DidPresenterChange || args.DidSizeChange ||
                args.DidVisibilityChange || args.DidPositionChange))
                SetWindowHidden(!sender.IsVisible);
        }

        public void SetWindowHidden(bool hidden)
        {
            hidden |= _window?.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
            if (hidden == _drawingPaused) return;
            _drawingPaused = hidden;
            if (hidden)
            {
                foreach (var tile in view._tiles.Values) tile.SetMotionPaused(true);
                view.StopTimers();
                view.ResetDetailEffects();
                return;
            }
            view.ResumeTimers();
            view.RedrawDetailRefresh();
            view.QueueViewportUpdate();
        }

        public void ConfigureTile(WorkspaceGaugeTile tile) =>
            tile.Clock = view._clock ??= new WorkspaceGaugeTile.GaugeClock(view.Dispatcher);

        public void UpdateTile(WorkspaceGaugeTile tile, bool entering, bool inView, bool grouped)
        {
            if (entering) tile.ApplyTheme();
            tile.SetMotionPaused(!inView);
            tile.SetGrouping(grouped);
        }

        public void SetDetailInset(double inset) => view.DetailScrollSpacer.HeightRequest = inset;

        public Task ScrollToAsync(double offset) =>
            view.AccountScroll.ScrollToAsync(0, offset, animated: false);
    }
}
