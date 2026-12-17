using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

/// <summary>
/// Line-art weather icons on a 24-unit grid, drawn as filled outlines so one Path paints them in the accent.
/// Show them in a 24×24 Path inside a Viewbox. Segoe Fluent Icons has only a sun, a moon and a plain cloud.
/// </summary>
internal static class WeatherIcons
{
    private const double Line = 1.6, Gap = 1.3;
    private static readonly Pen Pen = Frozen(new Pen(Brushes.Black, Line) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
    private static readonly Dictionary<WeatherIcon, Geometry> Icons = Enum.GetValues<WeatherIcon>().ToDictionary(icon => icon, Build);

    public static Geometry For(WeatherIcon icon) => Icons[icon];

    private static Geometry Build(WeatherIcon icon) => Frozen(icon switch
    {
        WeatherIcon.Sun => Outline(Sun(12, 12, 4.2, 6.6, 9.2)),
        WeatherIcon.Moon => Outline(Moon(11.5, 12.5, 7.5)),
        WeatherIcon.PartlySunny => Behind(Outline(Sun(8.6, 8.4, 3.1, 5, 6.8)), Cloud(0.74, 5.6, 5.2)),
        WeatherIcon.PartlyCloudyNight => Behind(Outline(Moon(8.4, 8.8, 5.2)), Cloud(0.74, 5.6, 5.2)),
        WeatherIcon.Cloud => Outline(Cloud(1, 0, 0.5)),
        WeatherIcon.Fog => Under(Lines((5, 17, 19, 17), (7.5, 20.5, 16.5, 20.5))),
        WeatherIcon.Drizzle => Under(Lines((8.6, 16.6, 8.1, 18.1), (12.6, 16.6, 12.1, 18.1), (16.6, 16.6, 16.1, 18.1), (10.6, 19.9, 10.1, 21.4), (14.6, 19.9, 14.1, 21.4))),
        WeatherIcon.Rain => Under(Lines((8.6, 16.4, 7.3, 20.6), (12.6, 16.4, 11.3, 20.6), (16.6, 16.4, 15.3, 20.6))),
        WeatherIcon.Snow => Under(new GeometryGroup { Children = { Flake(7.8, 17.9), Flake(16.2, 17.9), Flake(12, 20.9) } }),
        WeatherIcon.Storm => Under(Polyline((13.2, 14.6), (10.8, 18.3), (13.4, 18.3), (11.2, 22))),
        _ => Outline(Cloud(1, 0, 0.5))
    });

    /// <summary>A cloud raised to leave room below it for rain, snow, fog or lightning.</summary>
    private static Geometry Under(Geometry below) =>
        new GeometryGroup { FillRule = FillRule.Nonzero, Children = { Outline(Cloud(0.9, 1.2, -2.4)), Outline(below) } };

    /// <summary>A sun or moon peeking out from behind a cloud: the part the cloud covers, plus a small gap, is cut away.</summary>
    private static Geometry Behind(Geometry back, Geometry cloud)
    {
        var cover = Geometry.Combine(cloud, cloud.GetWidenedPathGeometry(new Pen(Brushes.Black, Line + 2 * Gap)), GeometryCombineMode.Union, null);
        return new GeometryGroup { FillRule = FillRule.Nonzero, Children = { Geometry.Combine(back, cover, GeometryCombineMode.Exclude, null), Outline(cloud) } };
    }

    private static Geometry Outline(Geometry shape) => shape.GetWidenedPathGeometry(Pen).GetOutlinedPathGeometry();

    /// <summary>Three overlapping circles on a flat base, scaled by <paramref name="s"/> and moved by (dx, dy). Unscaled it spans x 3.25–20.75, y 6–18.</summary>
    private static Geometry Cloud(double s, double dx, double dy)
    {
        Point P(double x, double y) => new(x * s + dx, y * s + dy);
        var figure = new PathFigure { StartPoint = P(7.25, 18), IsClosed = true, IsFilled = true };
        figure.Segments.Add(new ArcSegment(P(6.85, 10.02), new Size(4 * s, 4 * s), 0, false, SweepDirection.Clockwise, true));
        figure.Segments.Add(new ArcSegment(P(16.65, 10), new Size(5 * s, 5 * s), 0, false, SweepDirection.Clockwise, true));
        figure.Segments.Add(new ArcSegment(P(16.75, 18), new Size(4 * s, 4 * s), 0, true, SweepDirection.Clockwise, true));
        figure.Segments.Add(new LineSegment(P(7.25, 18), true));
        return new PathGeometry(new[] { figure });
    }

    private static Geometry Sun(double x, double y, double radius, double rayFrom, double rayTo)
    {
        var sun = new GeometryGroup { Children = { new EllipseGeometry(new Point(x, y), radius, radius) } };
        for (int i = 0; i < 8; i++)
        {
            double angle = i * Math.PI / 4, cos = Math.Cos(angle), sin = Math.Sin(angle);
            sun.Children.Add(new LineGeometry(new Point(x + cos * rayFrom, y + sin * rayFrom), new Point(x + cos * rayTo, y + sin * rayTo)));
        }
        return sun;
    }

    /// <summary>A crescent: a disc with a smaller disc taken out of its upper right.</summary>
    private static Geometry Moon(double x, double y, double radius) => Geometry.Combine(
        new EllipseGeometry(new Point(x, y), radius, radius),
        new EllipseGeometry(new Point(x + radius * 0.6, y - radius * 0.53), radius * 0.8, radius * 0.8), GeometryCombineMode.Exclude, null);

    private static Geometry Flake(double x, double y, double r = 1.55) => Lines(
        (x, y - r, x, y + r), (x - r * 0.87, y - r / 2, x + r * 0.87, y + r / 2), (x - r * 0.87, y + r / 2, x + r * 0.87, y - r / 2));

    private static Geometry Lines(params (double X1, double Y1, double X2, double Y2)[] lines)
    {
        var group = new GeometryGroup();
        foreach (var (x1, y1, x2, y2) in lines) group.Children.Add(new LineGeometry(new Point(x1, y1), new Point(x2, y2)));
        return group;
    }

    private static Geometry Polyline(params (double X, double Y)[] points)
    {
        var figure = new PathFigure { StartPoint = new Point(points[0].X, points[0].Y), IsFilled = false };
        foreach (var (x, y) in points.Skip(1)) figure.Segments.Add(new LineSegment(new Point(x, y), true));
        return new PathGeometry(new[] { figure });
    }

    private static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }
}

/// <summary><see cref="WeatherIcon"/> → its icon geometry.</summary>
internal sealed class WeatherIconConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is WeatherIcon icon ? WeatherIcons.For(icon) : null;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A share (0–1) → a star width, so grid columns can split a bar by proportion.</summary>
internal sealed class StarConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new GridLength(value is double share && double.IsFinite(share) ? Math.Max(0, share) : 0, GridUnitType.Star);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
