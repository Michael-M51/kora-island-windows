using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KoraIsland.App.Views;

/// <summary>
/// A rounded card of setting rows with a hairline between each visible row, like a grouped list. Rows that are
/// collapsed take their line with them. With no <see cref="Fill"/> it is a plain group inside another card.
/// </summary>
public class SettingsCard : StackPanel
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(SettingsCard),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty DividerProperty = DependencyProperty.Register(nameof(Divider), typeof(Brush), typeof(SettingsCard),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double Radius = 12, Inset = 16;
    private double[] _lines = Array.Empty<double>();

    public SettingsCard()
    {
        SetResourceReference(FillProperty, "Surface");
        SetResourceReference(DividerProperty, "Stroke");
    }

    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? Divider { get => (Brush?)GetValue(DividerProperty); set => SetValue(DividerProperty, value); }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var size = base.ArrangeOverride(arrangeSize);
        var lines = new List<double>();
        foreach (UIElement child in InternalChildren.OfType<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).Skip(1))
            lines.Add(VisualTreeHelper.GetOffset(child).Y);
        // Rows moved without the card changing size (one collapsed as another grew): draw the lines again.
        if (!lines.SequenceEqual(_lines)) { _lines = lines.ToArray(); InvalidateVisual(); }
        return size;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var bounds = new Rect(RenderSize);
        if (Fill is not null) dc.DrawRoundedRectangle(Fill, null, bounds, Radius, Radius);
        if (Divider is null || bounds.Width <= Inset * 2) return;
        // One device pixel, on the pixel grid, so the line stays sharp at any scaling.
        double pixel = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        foreach (var y in _lines)
            dc.DrawRectangle(Divider, null, new Rect(Inset, Math.Round(y * pixel) / pixel, bounds.Width - Inset * 2, 1 / pixel));
    }
}
