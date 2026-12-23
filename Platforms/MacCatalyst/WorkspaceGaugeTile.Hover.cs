using CoreGraphics;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    private const string MistAnimation = "CardMist";
    private readonly HoverMist _mist = new();
    private readonly GraphicsView _mistView = new() { InputTransparent = true };

    private void CreateHoverBackground()
    {
        _mistView.Drawable = _mist;
        _mistView.SizeChanged += (_, _) => { if (_mist.Active) DrawMist(); };
        Children.Add(_mistView);
        Unloaded += (_, _) => ClearMacHover();
    }

    internal void ClearMacHover()
    {
        if (!_hover && !_pressed && !_mist.Active) return;
        _hover = _pressed = false;
        UpdateCardHighlight();
    }

    private void UpdateHoverBackground()
    {
        // A second limit can block use even if the first still has capacity.
        int limiting = -1;
        if (_hover && !_error && _account?.RequiresSubscription == false)
        {
            for (int i = 0; i < _frame.Meters.Length; i++)
                if (_quotas[i].Limit > 0 && (limiting < 0 ||
                    _frame.Meters[i].Remaining < _frame.Meters[limiting].Remaining))
                    limiting = i;
        }

        if (limiting < 0 && !_mist.Active) return;
        if (limiting >= 0 && _mist.Active && _mist.Tint == _frame.Meters[limiting].Ink &&
            _mist.Remaining == _frame.Meters[limiting].Remaining) return;
        _mist.Active = limiting >= 0;
        if (_mist.Active)
        {
            var meter = _frame.Meters[limiting];
            _mist.Tint = meter.Ink;
            _mist.Remaining = meter.Remaining;
        }
        // Paint at full strength immediately, before the first animation tick.
        DrawMist();
        if (_mist.GpuActive || !_mist.Active || !IsLoaded || UIKit.UIAccessibility.IsReduceMotionEnabled)
        {
            this.AbortAnimation(MistAnimation);
            return;
        }
        if (this.AnimationIsRunning(MistAnimation)) return;

        float start = _mist.Phase;
        new Animation(progress =>
        {
            if (_mist.GpuActive) { this.AbortAnimation(MistAnimation); return; }
            _mist.Phase = start + (float)progress * MathF.Tau;
            DrawMist();
        }).Commit(this, MistAnimation, rate: 32, length: CardMotion.MistMs,
            repeat: () => !_mist.GpuActive && IsLoaded && _mist.Active && !UIKit.UIAccessibility.IsReduceMotionEnabled);
    }

    private sealed partial class HoverMist : IDrawable
    {
        internal Color Tint = Colors.Transparent;
        internal bool Active, GpuActive;
        internal float Remaining, Phase;

        internal static readonly CGColorSpace Rgb = CGColorSpace.CreateDeviceRGB();

        public void Draw(ICanvas canvas, RectF bounds)
        {
            if (!Active || GpuActive || bounds.Width <= 0 || bounds.Height <= 0) return;
            var pixels = Render(Tint, Remaining, Phase);
            using var provider = new CGDataProvider(pixels);
            using var bitmap = new CGImage(Width, Height, 8, 32, Width * 4, Rgb,
                CGBitmapFlags.Last, provider, null, true, CGColorRenderingIntent.Default);
            using var image = UIKit.UIImage.FromImage(bitmap);
            image.Draw(new CGRect(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        }
    }
}
