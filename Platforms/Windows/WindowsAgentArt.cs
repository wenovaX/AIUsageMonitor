#if WINDOWS_PROJECTS
using AIUsageMonitor.Services;
using Microsoft.Maui.Platform;
using Point = Windows.Foundation.Point;
using WinXaml = Microsoft.UI.Xaml;
using U = Microsoft.UI.Xaml.Controls;
using M = Microsoft.UI.Xaml.Media;
using S = Microsoft.UI.Xaml.Shapes;

namespace AIUsageMonitor.Views;

// The workspace button and both native pickers use the same theme and vector marks.
// Keep the brushes local to one palette snapshot. Never retain a dialog in a static field.
internal sealed class WindowsAgentArt(bool codex)
{
    private readonly string _prefix = codex ? "CodexLaunch" : "AgyLaunch";
    internal string Accent => codex ? "CodexAccent" : "AntigravityAccent";
    internal string Secondary => codex ? "CodexSecondary" : "AntigravitySecondary";
    internal string Start => _prefix + "Start";
    internal string End => _prefix + "End";
    internal string Spark => _prefix + "Spark";
    internal const string Ink = "AgentLaunchText";

    internal static M.SolidColorBrush Tint(string role, float alpha = 1) =>
        new(AppPalette.Get(role).WithAlpha(alpha).ToWindowsColor());

    private static M.GradientStop Stop(string role, double offset, float alpha = 1) =>
        new() { Color = AppPalette.Get(role).WithAlpha(alpha).ToWindowsColor(), Offset = offset };

    internal static M.LinearGradientBrush Wash(string from, string to, float first = 1, float last = 1) =>
        new()
        {
            StartPoint = new Point(0, .1), EndPoint = new Point(1, .85),
            GradientStops = { Stop(from, 0, first), Stop(to, 1, last) }
        };

    internal static M.RadialGradientBrush Glow(string role, float alpha, double x = .5, double y = .5,
        double radiusX = .5, double radiusY = .5) => new()
    {
        Center = new Point(x, y), GradientOrigin = new Point(x, y), RadiusX = radiusX, RadiusY = radiusY,
        GradientStops = { Stop(role, 0, alpha), Stop(role, 1, 0) }
    };

    internal U.Grid Enamel(double radius, bool account = false)
    {
        var chrome = new U.Grid
        {
            CornerRadius = new WinXaml.CornerRadius(radius), Background = Wash(Start, account ? "AgyLaunchEnd" : End),
            BorderBrush = Tint(Spark, .52f), BorderThickness = new WinXaml.Thickness(1), IsHitTestVisible = false
        };
        chrome.Children.Add(new U.Border
        {
            Background = new M.LinearGradientBrush
            {
                StartPoint = new Point(.5, 0), EndPoint = new Point(.5, .65),
                GradientStops = { Stop(Ink, 0, .18f), Stop(Ink, 1, 0) }
            }
        });
        return chrome;
    }

    internal U.Grid Badge(double size, bool account = false)
    {
        var badge = Enamel(size * .31, account);
        badge.Width = badge.Height = size;
        badge.Children.Add(Mark(size * .54, account));
        return badge;
    }

    internal U.Grid WorkspaceEmblem()
    {
        var orbit = new U.Grid
        {
            Width = 194, Height = 100, IsHitTestVisible = false,
            Background = Glow(Accent, .2f, radiusX: .5, radiusY: .5)
        };
        foreach (var angle in new[] { -15, 15 })
            orbit.Children.Add(new S.Ellipse
            {
                Width = 151, Height = 52, Stroke = Tint(angle < 0 ? Accent : Secondary, .38f),
                RenderTransformOrigin = new Point(.5, .5), RenderTransform = new M.RotateTransform { Angle = angle }
            });
        var folder = new U.Grid { Width = 71, Height = 57 };
        folder.Children.Add(new U.Border
        {
            Background = Tint(Start), CornerRadius = new WinXaml.CornerRadius(6), Margin = new WinXaml.Thickness(0, 0, 38, 34)
        });
        folder.Children.Add(new U.Border
        {
            Background = Tint(Start), CornerRadius = new WinXaml.CornerRadius(8), Margin = new WinXaml.Thickness(0, 7, 0, 0)
        });
        folder.Children.Add(new U.Border
        {
            Background = Tint(Ink, .85f), CornerRadius = new WinXaml.CornerRadius(4), Margin = new WinXaml.Thickness(6, 11, 6, 23)
        });
        var front = Enamel(8);
        front.Margin = new WinXaml.Thickness(0, 16, 0, 0);
        front.Children.Add(Mark(23));
        folder.Children.Add(front);
        orbit.Children.Add(folder);
        foreach (var direction in new[] { -1, 1 })
        {
            var path = new M.PathGeometry();
            Star(path, 6, 6, 6);
            orbit.Children.Add(new S.Path
            {
                Width = 12, Height = 12, Fill = Tint(direction < 0 ? Secondary : Accent), Data = path,
                RenderTransform = new M.TranslateTransform { X = 63 * direction, Y = -21 * direction }
            });
        }
        return orbit;
    }

    internal U.Viewbox Mark(double size, bool account = false)
    {
        var canvas = new U.Canvas { Width = 18, Height = 18 };
        var path = new M.PathGeometry();
        var symbol = new S.Path { Data = path, Fill = Tint(Spark) };
        if (account)
        {
            var head = new S.Ellipse { Width = 6.5, Height = 6.5, Fill = Tint(Ink) };
            U.Canvas.SetLeft(head, 4);
            U.Canvas.SetTop(head, 1);
            var shoulders = new U.Border { Width = 13, Height = 6, CornerRadius = new WinXaml.CornerRadius(3), Background = Tint(Ink) };
            U.Canvas.SetLeft(shoulders, 1);
            U.Canvas.SetTop(shoulders, 10);
            canvas.Children.Add(head);
            canvas.Children.Add(shoulders);
            Star(path, 15, 5, 3);
        }
        else if (codex)
        {
            symbol.Fill = null;
            symbol.Stroke = Tint(Spark);
            symbol.StrokeThickness = 2.1;
            symbol.StrokeLineJoin = M.PenLineJoin.Round;
            symbol.StrokeStartLineCap = symbol.StrokeEndLineCap = M.PenLineCap.Round;
            path.Figures.Add(new M.PathFigure
            {
                StartPoint = new Point(2, 4),
                Segments = { new M.LineSegment { Point = new(7, 9) }, new M.LineSegment { Point = new(2, 14) } }
            });
            path.Figures.Add(new M.PathFigure
            {
                StartPoint = new Point(9, 14), Segments = { new M.LineSegment { Point = new(16, 14) } }
            });
        }
        else
        {
            Star(path, 7, 10, 7);
            Star(path, 14, 4, 3.3);
        }
        canvas.Children.Add(symbol);
        return new U.Viewbox
        {
            Width = size, Height = size, Child = canvas,
            VerticalAlignment = WinXaml.VerticalAlignment.Center, HorizontalAlignment = WinXaml.HorizontalAlignment.Center
        };
    }

    private static void Star(M.PathGeometry path, double x, double y, double r)
    {
        var k = r * .16;
        path.Figures.Add(new M.PathFigure
        {
            StartPoint = new Point(x, y - r), IsClosed = true,
            Segments =
            {
                new M.QuadraticBezierSegment { Point1 = new(x + k, y - k), Point2 = new(x + r, y) },
                new M.QuadraticBezierSegment { Point1 = new(x + k, y + k), Point2 = new(x, y + r) },
                new M.QuadraticBezierSegment { Point1 = new(x - k, y + k), Point2 = new(x - r, y) },
                new M.QuadraticBezierSegment { Point1 = new(x - k, y - k), Point2 = new(x, y - r) }
            }
        });
    }
}
#endif
