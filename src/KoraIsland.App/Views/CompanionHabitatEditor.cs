using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

internal sealed class CompanionHabitatEditor : UserControl, IDisposable
{
    private readonly CompanionService _service;
    private readonly CompanionScene _scene;
    private readonly ComboBox _habitats = CompanionUi.Choice("Decorating habitat");
    private readonly ComboBox _palette = CompanionUi.Choice("Decoration to place");
    private readonly ComboBox _objects = CompanionUi.Choice("Placed decoration");
    private readonly TextBlock _feedback = CompanionUi.Note("Choose an object, press Place, then click its spot in the habitat.");
    private readonly TextBlock _selection = CompanionUi.Note("");
    private readonly TextBox _x = CompanionUi.Field("Decoration X position", 6);
    private readonly TextBox _y = CompanionUi.Field("Decoration Y position", 6);
    private readonly Image _preview;
    private readonly Button _move;
    private readonly Button _remove;
    private readonly Button _place;
    private Guid _habitatId;
    private Guid? _selected;
    private string? _placing;
    private bool _moving;
    private bool _refreshing;
    private bool _disposed;

    public CompanionHabitatEditor(CompanionService service, bool compact)
    {
        _service = service;
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        AutomationProperties.SetName(this, "Habitat decorator");
        var body = new StackPanel();
        body.Children.Add(CompanionUi.Label("Habitat")); body.Children.Add(_habitats);
        _scene = new CompanionScene { Editing = true, Width = compact ? 320 : 640, Height = compact ? 160 : 320, HorizontalAlignment = HorizontalAlignment.Center, Focusable = true };
        AutomationProperties.SetName(_scene, "Decoration placement canvas");
        AutomationProperties.SetHelpText(_scene, "Click to select. Place or Move then click a destination. Arrow keys move the selected object. Delete removes it. Escape cancels.");
        _scene.ToolTip = "Click to select or place. Arrow keys move the selection; Delete removes; Escape cancels.";
        var sceneBorder = CompanionUi.SceneBorder(_scene);
        _scene.GotKeyboardFocus += (_, _) => sceneBorder.SetResourceReference(Border.BorderBrushProperty, "Accent");
        _scene.LostKeyboardFocus += (_, _) => sceneBorder.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        body.Children.Add(sceneBorder);
        var palette = new DockPanel();
        _preview = CompanionUi.Image(CompanionArt.DecorationIcon("box"), 40);
        _preview.Margin = new Thickness(0, 0, 8, 0); DockPanel.SetDock(_preview, Dock.Left); palette.Children.Add(_preview);
        palette.Children.Add(_palette); body.Children.Add(CompanionUi.Label("Decoration")); body.Children.Add(palette);
        var placeActions = new WrapPanel();
        placeActions.Children.Add(_place = CompanionUi.Button("Place object", BeginPlace, "Select a decoration, then click a valid spot in this habitat."));
        placeActions.Children.Add(CompanionUi.Button("Cancel", Cancel, "Cancel placement or movement and clear the selection."));
        body.Children.Add(placeActions);
        body.Children.Add(_feedback);
        body.Children.Add(CompanionUi.Label("Objects in this home")); body.Children.Add(_objects);
        body.Children.Add(_selection);
        var objectActions = new WrapPanel();
        objectActions.Children.Add(_move = CompanionUi.Button("Move object", () =>
        {
            if (_selected is not null)
            {
                _moving = true; _placing = null;
                _scene.PlacementDecorationId = _service.Collection.Habitats.FirstOrDefault(h => h.Id == _habitatId)?.Decorations.FirstOrDefault(x => x.Id == _selected)?.ContentId;
                _feedback.Text = "Click a destination for the selected object, or use the arrow keys."; _scene.Focus();
            }
        }, "Move the selected object by clicking a new position. Arrow keys also move it."));
        objectActions.Children.Add(_remove = CompanionUi.Button("Remove object", Remove, "Remove the selected decoration from this home. It stays available to place again."));
        body.Children.Add(objectActions);
        var positions = new Grid { Margin = new Thickness(0, 3, 0, 4) };
        positions.ColumnDefinitions.Add(new ColumnDefinition()); positions.ColumnDefinitions.Add(new ColumnDefinition()); positions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _x.Margin = new Thickness(0, 0, 5, 0); _y.Margin = new Thickness(0, 0, 5, 0);
        var xField = new StackPanel(); xField.Children.Add(CompanionUi.Note("X")); xField.Children.Add(_x);
        var yField = new StackPanel(); yField.Children.Add(CompanionUi.Note("Y")); yField.Children.Add(_y);
        positions.Children.Add(xField); Grid.SetColumn(yField, 1); positions.Children.Add(yField);
        var apply = CompanionUi.Button("Set position", ApplyPosition, "Place or move the selected object at these coordinates, measured on a 320 by 160 pixel habitat.");
        apply.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(apply, 2); positions.Children.Add(apply); body.Children.Add(positions);
        body.Children.Add(CompanionUi.Note("Coordinates use the 320 × 160 habitat. Placement stays inside the habitat and on the object's land or water. Starter objects are ready now; Moments can unlock more."));
        Content = body;
        _habitats.SelectionChanged += (_, _) => { if (!_refreshing && _habitats.SelectedValue is Guid id) SetHabitat(id); };
        _palette.SelectionChanged += (_, _) => { if (_palette.SelectedValue is string id) _preview.Source = CompanionArt.DecorationIcon(id); };
        _objects.SelectionChanged += (_, _) =>
        {
            if (_refreshing) return;
            _selected = _objects.SelectedValue is Guid id ? id : null;
            _placing = null; _moving = false; _scene.PlacementDecorationId = null; RefreshSelection();
        };
        _scene.SceneClick += SceneClick;
        _scene.PreviewKeyDown += OnKeyDown;
        service.Changed += Refresh;
        Loaded += (_, _) => { Refresh(); AttachScene(); };
        Unloaded += (_, _) => service.DetachScene(_scene);
        _x.Text = "160"; _y.Text = "110";
    }

    public void SetHabitat(Guid habitatId)
    {
        if (_disposed) return;
        if (_habitatId != habitatId)
        {
            _habitatId = habitatId; _selected = null; _placing = null; _moving = false;
            _scene.PlacementDecorationId = null;
            _feedback.Text = "Choose an object, press Place, then click its spot in the habitat.";
        }
        Refresh(); AttachScene();
    }

    private void AttachScene()
    {
        if (IsLoaded && _habitatId != Guid.Empty) _service.AttachScene(_scene, _habitatId);
    }

    private void BeginPlace()
    {
        if (_palette.SelectedValue is not string contentId) return;
        _placing = contentId; _moving = false; _selected = null;
        _scene.PlacementDecorationId = contentId;
        _scene.SelectedDecorationId = null; _scene.InvalidateVisual();
        _feedback.Text = "Place " + (CompanionCatalog.DecorationFor(contentId)?.Name ?? CompanionUi.Title(contentId)) + ". Click a spot, or enter X and Y below. Escape cancels.";
        _scene.Focus();
    }

    private void SceneClick(double x, double y)
    {
        _scene.Focus();
        x = Math.Round(x); y = Math.Round(y);
        if (_placing is string contentId)
        {
            if (_service.PlaceDecoration(_habitatId, contentId, x, y))
            {
                _placing = null;
                _scene.PlacementDecorationId = null;
                _selected = _service.Collection.Habitats.FirstOrDefault(h => h.Id == _habitatId)?.Decorations.LastOrDefault()?.Id;
                _feedback.Text = "Object placed. Select it to move or remove it.";
            }
            else _feedback.Text = "That spot does not fit this object. Try a little farther inside its land or water area.";
            Refresh(); return;
        }
        if (_moving && _selected is Guid selected)
        {
            _feedback.Text = _service.MoveDecoration(_habitatId, selected, x, y) ? "Object moved." : "That spot does not fit. Keep the object inside its land or water area.";
            _moving = false; _scene.PlacementDecorationId = null; Refresh(); return;
        }
        _selected = _scene.HitDecoration(new Point(x, y));
        _scene.PlacementDecorationId = null;
        _feedback.Text = _selected is null ? "Choose a decoration to place, or click an existing object to select it." : "Selected. Move, remove, or use the arrow keys.";
        RefreshSelection();
    }

    private void ApplyPosition()
    {
        if (!double.TryParse(_x.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var x) ||
            !double.TryParse(_y.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var y) || !double.IsFinite(x) || !double.IsFinite(y))
        { _feedback.Text = "Enter a number for X and Y."; return; }
        if (_placing is not null || _selected is not null) { _moving = _placing is null && _selected is not null; SceneClick(x, y); }
        else { BeginPlace(); SceneClick(x, y); }
    }

    private void Remove()
    {
        if (_selected is not Guid selected) return;
        _service.RemoveDecoration(_habitatId, selected);
        _selected = null; _moving = false;
        _scene.PlacementDecorationId = null;
        _feedback.Text = "Object removed. You can place it again at any time."; Refresh();
    }

    private void Cancel()
    {
        _placing = null; _moving = false; _selected = null;
        _scene.PlacementDecorationId = null;
        _feedback.Text = "Placement cancelled. Your habitat is saved."; RefreshSelection();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Cancel(); e.Handled = true; return; }
        if (e.Key == Key.Delete) { Remove(); e.Handled = true; return; }
        if (_selected is not Guid selected) return;
        var item = _service.Collection.Habitats.FirstOrDefault(x => x.Id == _habitatId)?.Decorations.FirstOrDefault(x => x.Id == selected);
        if (item is null) return;
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1 : 4;
        double dx = e.Key switch { Key.Left => -step, Key.Right => step, _ => 0 };
        double dy = e.Key switch { Key.Up => -step, Key.Down => step, _ => 0 };
        if (dx == 0 && dy == 0) return;
        _feedback.Text = _service.MoveDecoration(_habitatId, selected, item.Position.X + dx, item.Position.Y + dy) ? "Object moved." : "The object must stay inside its land or water area.";
        e.Handled = true; RefreshSelection();
    }

    private void Refresh()
    {
        if (_disposed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(Refresh)); return; }
        _refreshing = true;
        try
        {
            var habitat = _service.Collection.Habitats.FirstOrDefault(x => x.Id == _habitatId);
            _habitats.ItemsSource = _service.Collection.Habitats.Select(x => new CompanionChoice(x.Id, x.Name)).ToArray();
            _habitats.SelectedValue = _habitatId;
            var paletteId = _palette.SelectedValue;
            var preset = habitat is null ? null : CompanionCatalog.HabitatFor(habitat.Kind);
            _palette.ItemsSource = CompanionCatalog.Decorations.Where(x =>
                (string.IsNullOrEmpty(x.UnlockId) || _service.Collection.Unlocks.Contains(x.UnlockId)) &&
                (habitat is null || x.Habitats.Contains(habitat.Kind)) &&
                (preset is null || x.Surface == CompanionSurface.Either || (x.Surface == CompanionSurface.Water ? preset.WaterRegions.Count > 0 : preset.DryRegions.Count > 0)))
                .Select(x => new CompanionChoice(x.Id, x.Name)).ToArray();
            _palette.SelectedValue = paletteId;
            if (_palette.SelectedIndex < 0) _palette.SelectedIndex = 0;
            _place.IsEnabled = _palette.SelectedValue is string;
            _objects.ItemsSource = habitat?.Decorations.Select(x => new CompanionChoice(x.Id, CompanionCatalog.DecorationFor(x.ContentId)?.Name ?? CompanionUi.Title(x.ContentId))).ToArray() ?? Array.Empty<CompanionChoice>();
            if (habitat is null || !habitat.Decorations.Any(x => x.Id == _selected)) _selected = null;
            _objects.SelectedValue = _selected;
            RefreshSelection();
        }
        finally { _refreshing = false; }
    }

    private void RefreshSelection()
    {
        var item = _service.Collection.Habitats.FirstOrDefault(x => x.Id == _habitatId)?.Decorations.FirstOrDefault(x => x.Id == _selected);
        _scene.SelectedDecorationId = _selected; _scene.InvalidateVisual();
        _move.IsEnabled = item is not null; _remove.IsEnabled = item is not null;
        _selection.Text = item is null ? "No object selected." : (CompanionCatalog.DecorationFor(item.ContentId)?.Name ?? CompanionUi.Title(item.ContentId)) + " · X " + item.Position.X.ToString("0", CultureInfo.CurrentCulture) + ", Y " + item.Position.Y.ToString("0", CultureInfo.CurrentCulture);
        if (item is not null)
        {
            if (!_x.IsKeyboardFocusWithin) _x.Text = item.Position.X.ToString("0", CultureInfo.CurrentCulture);
            if (!_y.IsKeyboardFocusWithin) _y.Text = item.Position.Y.ToString("0", CultureInfo.CurrentCulture);
        }
        if (!_refreshing)
        {
            _refreshing = true; _objects.SelectedValue = _selected; _refreshing = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        _service.Changed -= Refresh;
        _service.DetachScene(_scene);
        _scene.SceneClick -= SceneClick;
        _scene.PreviewKeyDown -= OnKeyDown;
    }
}
