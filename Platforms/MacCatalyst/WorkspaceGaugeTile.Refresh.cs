using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using Microsoft.Maui.Platform;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    private const string Fill = "quota.fill";
    private const string Spread = "quota.spread";
    private CALayer? _lights;
    private bool _cardInfoHidden;
    private bool _mistPaused;
    private RefreshPaint? _refreshPaint;

    internal void PauseMist(bool paused)
    {
        if (_mistPaused == paused) return;
        _mistPaused = paused;
        if (paused) StopRefreshMotion();
        else ResumeRefreshMotion();
    }

    private void ConfigureRefreshMotion()
    {
        _mistView.Loaded += (_, _) => ResumeRefreshMotion();
        _mistView.SizeChanged += (_, _) => ResumeRefreshMotion();
        _mistView.Unloaded += (_, _) => StopRefreshMotion();
    }

    internal void StopRefreshMotion()
    {
        ClearLights();
        _refreshPaint?.Stop();
        if (_refreshPhase == RefreshPhase.Idle && _refreshMessage != null)
        {
            _refreshMessage = null;
            UpdateDescription();
        }
        this.AbortAnimation(Fill);
        if (_frame.Previous == null) return;
        _frame.Previous = null;
        _gauge.Invalidate();
    }

    private void ShowMacRefresh(bool completed, bool failed, int version)
    {
        if (!completed)
        {
            if (_refreshPhase == RefreshPhase.Idle) StopRefreshMotion();
            else ResumeRefreshMotion();
            return;
        }

        ClearLights();
        if (_refreshPaint == null) Finish();
        else _refreshPaint.Complete(failed, Finish);

        void Finish()
        {
            if (version != _refreshFeedbackVersion) return;
            _refreshMessage = null;
            UpdateDescription();
        }
    }

    internal static void SetRefreshVisibility(VisualElement element, bool visible, bool animate)
    {
        if (element.Handler?.PlatformView is not UIView view) return;
        var layer = view.Layer;
        bool hidden = layer.Opacity == 0;
        if (hidden && !visible) return;
        layer.RemoveAnimation("quota.reveal");
        layer.Opacity = visible ? 1 : 0;
        if (!animate || !visible || !hidden || UIAccessibility.IsReduceMotionEnabled) return;
        using var fade = CABasicAnimation.FromKeyPath("opacity");
        fade.From = NSNumber.FromFloat(0);
        fade.To = NSNumber.FromFloat(1);
        fade.Duration = CardMotion.Reveal;
        fade.TimingFunction = CAMediaTimingFunction.FromName(CAMediaTimingFunction.EaseInEaseOut);
        layer.AddAnimation(fade, "quota.reveal");
    }

    private void ShowCardInfo(bool visible, bool animate = false)
    {
        // These text views are input-transparent. Changing UIView.Alpha makes UIKit
        // walk the focus hierarchy for every row of every queued card.
        _cardInfoHidden = !visible;
        void Set(VisualElement element) => SetRefreshVisibility(element, visible, animate);
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        Set(_name);
        Set(_statusText);
        foreach (var row in _quotaRows) Set(row);
        if (_resetAction != null)
        {
            _resetAction.IsVisible = visible && _dueRows != 0;
            Set(_resetAction);
        }
        CATransaction.Commit();
    }

    internal void ResumeRefreshMotion()
    {
        if (_mistPaused || _refreshPhase == RefreshPhase.Idle) return;
        ClearLights();
        var (outer, inner) = RefreshColors();
        _refreshPaint ??= new RefreshPaint(_mistView, ShowCardInfo);
        if (_refreshPaint.Start(_refreshPhase == RefreshPhase.Running, outer, inner))
            AddLights();
    }

    private void ClearLights()
    {
        _lights?.RemoveFromSuperLayer();
        _lights?.Dispose();
        _lights = null;
    }

    private void AddLights()
    {
        if (_frame.Meters.Length == 0 || !_gauge.IsVisible || _gauge.Handler?.PlatformView is not UIView gauge)
            return;
        var bounds = gauge.Bounds;
        var lights = _lights = new CALayer { Frame = bounds };
        gauge.Layer.AddSublayer(lights);
        Span<PointF> points = stackalloc PointF[WorkspaceGaugeDrawable.MaxPoints];
        var lightColor = AppPalette.Get("GaugeRefreshLight").ToPlatform().CGColor;
        for (int i = 0; i < _frame.Meters.Length; i++)
        {
            int count = WorkspaceGaugeDrawable.Trace(points, (float)bounds.Width, (float)bounds.Height, i, 1);
            if (count == 0) continue;
            using var path = new CGPath();
            path.MoveToPoint(points[0].X, points[0].Y);
            for (int j = 1; j < count; j++) path.AddLineToPoint(points[j].X, points[j].Y);
            using var trace = new CAShapeLayer
            {
                Frame = bounds, Path = path, FillColor = null, LineWidth = 2.5f,
                LineCap = CAShapeLayer.CapRound, StrokeColor = lightColor,
                Opacity = .72f, ShadowColor = lightColor, ShadowRadius = 2.5f,
                ShadowOffset = CGSize.Empty, ShadowOpacity = .5f
            };
            lights.AddSublayer(trace);
            Sweep("strokeStart", -.065f);
            Sweep("strokeEnd", 0);
            void Sweep(string key, float offset)
            {
                using var sweep = CABasicAnimation.FromKeyPath(key);
                // Follow the shrinking edge toward the percentage.
                sweep.From = NSNumber.FromFloat(1.065f + offset);
                sweep.To = NSNumber.FromFloat(offset);
                sweep.Duration = CardMotion.Sweep;
                sweep.RepeatCount = float.PositiveInfinity;
                trace.AddAnimation(sweep, key);
            }
        }
    }
}
