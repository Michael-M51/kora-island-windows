using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace KoraIsland.App.Views;

public partial class IslandWindow
{
    private ToggleButton? _pointedTab;

    private void InitializeTabDrag()
    {
        ModuleScroll.PreviewMouseLeftButtonDown += (_, e) =>
        {
            var tab = TabAt(e.GetPosition(ModuleScroll));
            if (tab == null || !ModuleScroll.CaptureMouse()) return;
            e.Handled = true;
            PointAt(tab);
        };
        ModuleScroll.PreviewMouseMove += (_, e) =>
        {
            if (!ModuleScroll.IsMouseCaptured) return;
            if (e.LeftButton != MouseButtonState.Pressed) { ModuleScroll.ReleaseMouseCapture(); return; }
            PointAt(TabAt(e.GetPosition(ModuleScroll)));
            e.Handled = true;
        };
        ModuleScroll.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!ModuleScroll.IsMouseCaptured) return;
            e.Handled = true;
            var tab = TabAt(e.GetPosition(ModuleScroll));
            ModuleScroll.ReleaseMouseCapture();
            if (tab == null) return;
            tab.Focus();
            Module_Click(tab, e);
        };
        ModuleScroll.LostMouseCapture += (_, e) =>
        {
            if (e.OriginalSource == ModuleScroll) PointAt(null);
        };
        ModuleScroll.IsVisibleChanged += (_, _) =>
        {
            if (!ModuleScroll.IsVisible && ModuleScroll.IsMouseCaptured) ModuleScroll.ReleaseMouseCapture();
        };
    }

    internal ToggleButton? TabAt(Point position)
    {
        if (!new Rect(ModuleScroll.RenderSize).Contains(position)) return null;
        var local = ModuleScroll.TranslatePoint(position, ModuleTabs);
        foreach (ToggleButton tab in ModuleTabs.Children)
        {
            if (tab.Visibility != Visibility.Visible || !tab.IsEnabled) continue;
            var bounds = new Rect(tab.TranslatePoint(default, ModuleTabs), tab.RenderSize);
            if (bounds.Contains(local)) return tab;
        }
        return null;
    }

    private void PointAt(ToggleButton? tab)
    {
        if (tab == _pointedTab) return;
        bool slide = _pointedTab != null && !ReducedMotion;
        _pointedTab = tab;
        Tween.To(TabMarker, OpacityProperty, tab == null ? 0 : .24, ReducedMotion ? 0 : 110);
        if (tab == null) return;
        TabMarker.Width = tab.ActualWidth;
        var left = tab.TranslatePoint(default, ModuleTabs).X;
        Tween.To(TabShift, TranslateTransform.XProperty, left, slide ? 95 : 0);
        if (ModuleScroll.ScrollableWidth > 0) tab.BringIntoView();
    }
}
