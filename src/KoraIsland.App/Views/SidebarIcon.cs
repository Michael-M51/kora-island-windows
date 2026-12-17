using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

/// <summary>Small two-tone illustrations on a shared 24-unit grid. Each page owns its outline and inlay.</summary>
internal sealed class SidebarIcon : Control
{
    private sealed class Symbol(string light, string dark, string strokes, string fill)
    {
        public Brush Light { get; } = Ink(light);
        public Brush Dark { get; } = Ink(dark);
        public Geometry Strokes { get; } = Lines(strokes);
        public Geometry Fill { get; } = Lines(fill);

        private static Geometry Lines(string data)
        {
            var geometry = Geometry.Parse(data);
            geometry.Freeze();
            return geometry;
        }

        private static Brush Ink(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
    }

    private static readonly Dictionary<string, Symbol> Symbols = new()
    {
        ["Appearance"] = new("#984926", "#FFAF80",
            "M6,3 H18 Q21,3 21,6 V18 Q21,21 18,21 H6 Q3,21 3,18 V6 Q3,3 6,3 Z M3,17 L9,10 L15,17 M13,15 L17,11 L21,15",
            "M3,17 L9,10 L13,15 L17,11 L21,15 V18 Q21,21 18,21 H6 Q3,21 3,18 Z M14,7.5 A1.85,1.85 0 1 0 17.7,7.5 A1.85,1.85 0 1 0 14,7.5"),
        ["Behavior"] = new("#136B54", "#85DFBD",
            "M2,7 H6 M12,7 H22 M2,17 H12 M18,17 H22 M6,7 A3,3 0 1 0 12,7 A3,3 0 1 0 6,7 M12,17 A3,3 0 1 0 18,17 A3,3 0 1 0 12,17",
            "M6,7 A3,3 0 1 0 12,7 A3,3 0 1 0 6,7 M12,17 A3,3 0 1 0 18,17 A3,3 0 1 0 12,17"),
        ["Shortcuts"] = new("#305B94", "#94C8FF",
            "M5,5 H19 Q22,5 22,8 V16 Q22,19 19,19 H5 Q2,19 2,16 V8 Q2,5 5,5 Z M6,9 H6.1 M10,9 H10.1 M14,9 H14.1 M18,9 H18.1 M6,12 H6.1 M10,12 H10.1 M14,12 H14.1 M18,12 H18.1 M8,15.5 H16",
            "M3,13.5 H21 V17 Q21,18 19,18 H5 Q3,18 3,17 Z"),
        ["Modules"] = new("#714A95", "#CAB2FF",
            "M5,3 H8 Q10,3 10,5 V8 Q10,10 8,10 H5 Q3,10 3,8 V5 Q3,3 5,3 Z M14,6.5 H21 M17.5,3 V10 M5,14 H8 Q10,14 10,16 V19 Q10,21 8,21 H5 Q3,21 3,19 V16 Q3,14 5,14 Z M16,14 H19 Q21,14 21,16 V19 Q21,21 19,21 H16 Q14,21 14,19 V16 Q14,14 16,14 Z",
            "M4,4 H9 V9 H4 Z M15,15 H20 V20 H15 Z"),
        ["Weather"] = new("#91580C", "#FFD078",
            "M9,2 V4 M2,9 H3.6 M4,4 L5.3,5.3 M14,4 L12.7,5.3 M16,9 H14.4 M5,12 A4.5,4.5 0 1 1 13,10 M8,20 A3.5,3.5 0 0 1 8,13 A5.5,5.5 0 0 1 18.5,13 A3.5,3.5 0 0 1 18.5,20 Z",
            "M8,20 A3.5,3.5 0 0 1 8,13 A5.5,5.5 0 0 1 18.5,13 A3.5,3.5 0 0 1 18.5,20 Z"),
        ["VoiceGeneral"] = new("#A53F5A", "#FFA9BD",
            "M8.5,6 A3.5,3.5 0 0 1 15.5,6 V11 A3.5,3.5 0 0 1 8.5,11 Z M5,10 V11 A7,7 0 0 0 19,11 V10 M12,18 V21.5 M9,21.5 H15",
            "M8.5,6 A3.5,3.5 0 0 1 15.5,6 V11 A3.5,3.5 0 0 1 8.5,11 Z"),
        ["VoiceModels"] = new("#365D91", "#93C7FA",
            "M12,2 L22,7 L12,12 L2,7 Z M2,12 L12,17 L22,12 M2,17 L12,22 L22,17",
            "M12,2 L22,7 L12,12 L2,7 Z M2,12 L12,17 L22,12 V17 L12,22 L2,17 Z"),
        ["VoiceOutput"] = new("#006B78", "#87DEDE",
            "M3,8 V5 H15 V8 M9,5 V19 M6,19 H12 M15,12 H21 M15,15.5 H21 M15,19 H19",
            "M3,5 H15 V8 H3 Z"),
        ["VoiceDebug"] = new("#95462E", "#FFAC81",
            "M2,12 H6 L9.5,4 L14,20 L17.5,12 H22",
            "M3,14 H7 L9,9 L12,20 H6 Q3,20 3,17 Z"),
        ["VoiceAbout"] = new("#486758", "#A5D4B6",
            "M2.5,12 A9.5,9.5 0 1 0 21.5,12 A9.5,9.5 0 1 0 2.5,12 M10.5,11 H12 V16.5 M10,16.5 H14 M12,7.4 V7.6",
            "M2.5,12 A9.5,9.5 0 1 0 21.5,12 A9.5,9.5 0 1 0 2.5,12")
    };

    public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(nameof(Selected),
        typeof(bool), typeof(SidebarIcon), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public bool Selected { get => (bool)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (Tag is not string page || !Symbols.TryGetValue(page, out var icon)) return;
        var ink = Selected ? Foreground : Background is SolidColorBrush bg && Palette.IsLight(bg.Color.ToString()) ? icon.Light : icon.Dark;
        dc.PushOpacity(Selected ? 1 : 0.125);
        dc.DrawRoundedRectangle(Selected ? Background : ink, null, new Rect(RenderSize), 8, 8);
        dc.Pop();
        dc.PushTransform(new TranslateTransform((ActualWidth - 20) / 2, (ActualHeight - 20) / 2));
        dc.PushTransform(new ScaleTransform(20.0 / 24, 20.0 / 24));
        var pen = new Pen(ink, 1.9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.PushOpacity(0.28);
        dc.DrawGeometry(ink, null, icon.Fill);
        dc.Pop();
        dc.DrawGeometry(null, pen, icon.Strokes);
        dc.Pop();
        dc.Pop();
    }
}
