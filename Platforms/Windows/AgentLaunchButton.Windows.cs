#if WINDOWS_PROJECTS
using AIUsageMonitor.Services;
using WinXaml = Microsoft.UI.Xaml;
using U = Microsoft.UI.Xaml.Controls;
using M = Microsoft.UI.Xaml.Media;
using Anim = Microsoft.UI.Xaml.Media.Animation;
using Point = Windows.Foundation.Point;

namespace AIUsageMonitor.Views;

public sealed partial class AgentLaunchButton
{
    private U.Grid? _surface;
    private Anim.Storyboard? _glint;
    private Anim.DoubleAnimation? _sweep;

    public AgentLaunchButton()
    {
        Padding = 0;
        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += (_, _) => Glint();
        GestureRecognizers.Add(pointer);
        Pressed += (_, _) => SetPressed(true);
        Released += (_, _) => SetPressed(false);
        HandlerChanging += (_, _) => ClearSurface();
        Loaded += (_, _) => Paint(true);
        Unloaded += (_, _) => ClearSurface();
    }

    internal partial void Present(AiProvider provider, bool reveal)
    {
        _provider = provider;
        TextColor = AppPalette.Get(WindowsAgentArt.Ink);
        Paint(reveal);
    }

    private void ClearSurface()
    {
        _glint?.Stop();
        _glint = null;
        _sweep = null;
        _surface = null;
    }

    private void Paint(bool reveal)
    {
        if (_provider == null || Handler?.PlatformView is not U.Button button || !IsLoaded) return;
        var tint = AppPalette.Get(_provider == AiProvider.Codex ? "CodexLaunchStart" : "AgyLaunchStart");
        if (_surface != null && ReferenceEquals(button.Content, _surface) &&
            _paintedTitle == Text && ReferenceEquals(tint, _tint))
        {
            if (reveal) Glint();
            return;
        }

        ClearSurface();
        _tint = tint;
        _paintedTitle = Text;
        var art = new WindowsAgentArt(_provider == AiProvider.Codex);
        var surface = _surface = art.Enamel(CornerRadius);
        var line = new U.StackPanel
        {
            Orientation = U.Orientation.Horizontal, Spacing = 5,
            HorizontalAlignment = WinXaml.HorizontalAlignment.Center, VerticalAlignment = WinXaml.VerticalAlignment.Center
        };
        var mark = new U.Grid { Width = 17, Height = 17 };
        mark.Children.Add(new U.Border { Margin = new WinXaml.Thickness(-16), Background = WindowsAgentArt.Glow(art.Spark, .36f) });
        mark.Children.Add(art.Mark(16));
        line.Children.Add(mark);
        line.Children.Add(new U.TextBlock
        {
            Text = Text, FontSize = FontSize, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = WindowsAgentArt.Tint(WindowsAgentArt.Ink), VerticalAlignment = WinXaml.VerticalAlignment.Center
        });
        surface.Children.Add(line);

        // A compositor-driven glint leaves the actual hit target and keyboard focus untouched.
        var transform = new M.TranslateTransform { X = -56 };
        var shine = WindowsAgentArt.Wash(WindowsAgentArt.Ink, WindowsAgentArt.Ink, 0, 0);
        shine.StartPoint = new Point(.12, .24);
        shine.EndPoint = new Point(.88, .76);
        shine.GradientStops.Insert(1, new M.GradientStop
        {
            Offset = .5, Color = WindowsAgentArt.Tint(WindowsAgentArt.Ink, .2f).Color
        });
        surface.Children.Add(new U.Border
        {
            Background = shine, Width = 50, HorizontalAlignment = WinXaml.HorizontalAlignment.Left, RenderTransform = transform
        });
        _glint = new Anim.Storyboard();
        _sweep = new Anim.DoubleAnimation
        {
            From = -56, Duration = TimeSpan.FromSeconds(GlintDuration), FillBehavior = Anim.FillBehavior.Stop,
            EasingFunction = new Anim.SineEase { EasingMode = Anim.EasingMode.EaseInOut }
        };
        Anim.Storyboard.SetTarget(_sweep, transform);
        Anim.Storyboard.SetTargetProperty(_sweep, nameof(M.TranslateTransform.X));
        _glint.Children.Add(_sweep);
        button.Padding = button.BorderThickness = new WinXaml.Thickness(0);
        button.HorizontalContentAlignment = WinXaml.HorizontalAlignment.Stretch;
        button.VerticalContentAlignment = WinXaml.VerticalAlignment.Stretch;
        button.Content = surface;
        surface.Loaded += OnSurfaceLoaded;
    }

    private void OnSurfaceLoaded(object sender, WinXaml.RoutedEventArgs e)
    {
        ((U.Grid)sender).Loaded -= OnSurfaceLoaded;
        if (ReferenceEquals(sender, _surface)) Glint();
    }

    private void SetPressed(bool pressed)
    {
        if (_surface != null) _surface.Opacity = pressed ? .73 : 1;
    }

    private void Glint()
    {
        if (_glint == null || _sweep == null || _surface is not { ActualWidth: > 0 } surface || !CardMotion.Enabled) return;
        _glint.Stop();
        _sweep.To = surface.ActualWidth + 6;
        _glint.Begin();
    }
}
#endif
