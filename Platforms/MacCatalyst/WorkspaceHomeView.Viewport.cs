using AIUsageMonitor.PlatformAbstractions;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private sealed class WorkspaceViewportPlatform(WorkspaceHomeView view) : IWorkspaceViewport
    {
        private Foundation.NSObject? _motionObserver;
        public bool IsHidden { get; private set; }
        public double ContentHeight => view.AccountScroll.ContentSize.Height;

        public void Attach()
        {
            view.AccountScroll.HandlerChanged += (_, _) =>
            {
                if (view.AccountScroll.Handler?.PlatformView is not UIKit.UIScrollView scroll) return;
                // Do not delay a click while Catalyst distinguishes a tap from dragging.
                scroll.DelaysContentTouches = false;
                view.ApplyMacDetailInset(scroll);
            };
            view.AccountSearch.HandlerChanged += (_, _) =>
            {
                if (view.AccountSearch.Handler?.PlatformView is UIKit.UITextField field)
                    field.BorderStyle = UIKit.UITextBorderStyle.None;
            };
        }

        public void Show()
        {
            _motionObserver ??= UIKit.UIApplication.Notifications.ObserveReduceMotionStatusDidChange(view.OnMotionChanged);
            foreach (var tile in view._tiles.Values) tile.ResumeRefreshMotion();
        }

        public void Hide()
        {
            _motionObserver?.Dispose();
            _motionObserver = null;
            view.ClearMacHover();
            foreach (var tile in view._tiles.Values)
            {
                tile.StopRefreshMotion();
                tile.ClearRefillMarks();
            }
        }

        public void SetWindowHidden(bool hidden)
        {
            IsHidden = hidden;
            if (hidden)
            {
                view.StopTimers();
                view.StopDetailRefresh();
                view._spareTiles.Clear();
                view._viewport.Clear();
                foreach (var tile in view._tiles.Values) tile.SuspendDrawing();
                return;
            }
            foreach (var tile in view._tiles.Values) tile.ResumeDrawing();
            view.RedrawDetailRefresh();
            view.ResumeTimers();
        }

        public void ConfigureTile(WorkspaceGaugeTile tile) { }

        public void UpdateTile(WorkspaceGaugeTile tile, bool entering, bool inView, bool grouped) =>
            tile.PauseMist(!inView);

        public void SetDetailInset(double inset)
        {
            // Native content insets avoid remeasuring every card on each selection.
            if (view.AccountScroll.Handler?.PlatformView is UIKit.UIScrollView scroll)
                view.ApplyMacDetailInset(scroll);
        }

        public Task ScrollToAsync(double offset)
        {
            if (view.AccountScroll.Handler?.PlatformView is not UIKit.UIScrollView scroll)
                return view.AccountScroll.ScrollToAsync(0, offset, animated: false);
            scroll.SetContentOffset(new CoreGraphics.CGPoint(0, offset), false);
            return Task.CompletedTask;
        }
    }
}
