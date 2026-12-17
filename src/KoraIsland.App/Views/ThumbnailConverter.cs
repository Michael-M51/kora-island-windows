using System;
using System.Globalization;
using System.Windows.Data;
using KoraIsland.App.Services;

namespace KoraIsland.App.Views;

/// <summary>File path → Explorer thumbnail. Returns null while loading; the shelf re-binds when it is ready.</summary>
internal sealed class ThumbnailConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string path ? VisualService.Thumbnail(path) : null;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
