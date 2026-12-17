using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

internal sealed record CompanionVisual(Guid PetId, string SpeciesId, string ColorId, string Animation, double X, double Y,
    bool FacingLeft = false, double AnimationSeconds = 0, string Routine = "");
internal sealed record CompanionDecorationVisual(Guid Id, string ContentId, double X, double Y);

/// <summary>A single drawing surface for every habitat presentation. Its owner schedules frames.</summary>
internal sealed class CompanionScene : FrameworkElement
{
    private IReadOnlyList<CompanionVisual> _pets = Array.Empty<CompanionVisual>();
    private IReadOnlyList<CompanionDecorationVisual> _decorations = Array.Empty<CompanionDecorationVisual>();
    private string _habitatId = "nook";
    private Guid? _selected;
    private bool _editing, _transparent, _reducedMotion, _playing;
    private string? _placement;
    private Point? _pointer;
    private double _petScale = 1;
    private CompanionPoint? _playTarget;
    private string _playObjectId = "ball";

    public event Action<double, double>? SceneClick;
    public event Action<CompanionPoint>? SceneClicked;
    public string HabitatId { get => _habitatId; set { _habitatId = value; InvalidateVisual(); } }
    public IReadOnlyList<CompanionVisual> Pets { get => _pets; set { _pets = value; InvalidateVisual(); } }
    public IReadOnlyList<CompanionDecorationVisual> Decorations { get => _decorations; set { _decorations = value; InvalidateVisual(); } }
    public Guid? SelectedDecorationId { get => _selected; set { _selected = value; InvalidateVisual(); } }
    public bool Editing { get => _editing; set { _editing = value; Cursor = value ? Cursors.Cross : Cursors.Arrow; InvalidateVisual(); } }
    public bool Playing { get => _playing; set { _playing = value; Cursor = value ? Cursors.Hand : Editing ? Cursors.Cross : Cursors.Arrow; InvalidateVisual(); } }
    public CompanionPoint? PlayTarget { get => _playTarget; set { _playTarget = value; InvalidateVisual(); } }
    public string PlayObjectId { get => _playObjectId; set { _playObjectId = value; InvalidateVisual(); } }
    public bool TransparentBackground { get => _transparent; set { _transparent = value; InvalidateVisual(); } }
    public bool ReducedMotion { get => _reducedMotion; set { _reducedMotion = value; InvalidateVisual(); } }
    public double PetScale { get => _petScale; set { _petScale = Math.Clamp(value, 0.5, 2); InvalidateVisual(); } }
    public string? PlacementDecorationId { get => _placement; set { _placement = value; InvalidateVisual(); } }

    public CompanionScene()
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        System.Windows.Automation.AutomationProperties.SetName(this, "Companion habitat. Use the decoration controls to place and move objects.");
        MouseMove += (_, e) => { if (Editing) { _pointer = e.GetPosition(this); InvalidateVisual(); } };
        MouseLeave += (_, _) => { _pointer = null; if (Editing) InvalidateVisual(); };
        MouseLeftButtonDown += (_, e) =>
        {
            if (!Editing && !Playing) return;
            var native = ToHabitatPoint(e.GetPosition(this));
            SceneClick?.Invoke(native.X, native.Y);
            SceneClicked?.Invoke(native);
            e.Handled = true;
        };
    }

    public void SetFrame(string habitatId, IReadOnlyList<CompanionVisual> pets, IReadOnlyList<CompanionDecorationVisual> decorations)
    {
        _habitatId = habitatId; _pets = pets; _decorations = decorations;
        if (IsVisible) InvalidateVisual();
    }

    public void SetScene(CompanionHabitat habitat, IEnumerable<CompanionPetState> states, double elapsedSeconds = 0)
    {
        SetFrame(habitat.KindId, states.Select(x => new CompanionVisual(x.Pet.Id, x.Pet.SpeciesId, x.Pet.ColorId,
            CompanionSprites.Animation(x), x.Position.X, x.Position.Y, x.FacingLeft, x.AnimationSeconds, x.Routine)).ToArray(),
            habitat.Decorations.Select(x => new CompanionDecorationVisual(x.Id, x.ContentId, x.Position.X, x.Position.Y)).ToArray());
    }

    public Point GetNativePoint(Point point)
    {
        var layout = Layout();
        return new((point.X - layout.X) / layout.ScaleX, (point.Y - layout.Y) / layout.ScaleY);
    }
    public CompanionPoint ToHabitatPoint(Point point) { var native = GetNativePoint(point); return new(native.X, native.Y); }
    public Guid? HitDecoration(Point native)
    {
        foreach (var decoration in _decorations.Reverse())
        {
            var definition = CompanionCatalog.DecorationFor(decoration.ContentId);
            if (definition is not null && definition.Bounds(new(decoration.X, decoration.Y)).Contains(new CompanionPoint(native.X, native.Y))) return decoration.Id;
        }
        return null;
    }
    public Guid? HitDecoration(CompanionPoint native) => HitDecoration(new Point(native.X, native.Y));

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (!IsVisible || RenderSize.Width <= 0 || RenderSize.Height <= 0) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var layout = Layout();
        Rect SceneRect(double x, double y, double w, double h) => CompanionSprites.Snap(new(layout.X + x * layout.ScaleX, layout.Y + y * layout.ScaleY, w * layout.ScaleX, h * layout.ScaleY), dpi);
        // An invisible brush supplies a bounded editing hit area; passive windows use native click-through.
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (!TransparentBackground) drawing.DrawImage(CompanionArt.HabitatImage(_habitatId), SceneRect(0, 0, 320, 160));
        foreach (var decoration in _decorations.OrderBy(x => x.Y))
        {
            var definition = CompanionCatalog.DecorationFor(decoration.ContentId);
            if (definition is null) continue;
            var bounds = definition.Bounds(new(decoration.X, decoration.Y));
            var destination = SceneRect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            drawing.DrawImage(CompanionArt.DecorationIcon(decoration.ContentId), destination);
            if (Editing && SelectedDecorationId == decoration.Id)
            {
                var brush = TryFindResource("Accent") as Brush ?? Brushes.LightGoldenrodYellow;
                drawing.DrawRectangle(null, new Pen(brush, Math.Max(1 / dpi.DpiScaleX, 1)), new Rect(destination.X - 2, destination.Y - 2, destination.Width + 4, destination.Height + 4));
            }
        }
        foreach (var pet in _pets.OrderBy(x => x.Y))
        {
            var side = 32 * PetScale;
            var anchorY = pet.SpeciesId == "fish" ? 17 : 28;
            var destination = SceneRect(pet.X - side / 2, pet.Y - anchorY * PetScale, side, side);
            CompanionSprites.DrawPet(drawing, pet.SpeciesId, pet.ColorId, ReducedMotion ? "rest" : pet.Animation,
                destination, pet.FacingLeft, ReducedMotion ? 0 : CompanionSprites.FrameIndex(pet.Animation, pet.AnimationSeconds));
        }
        if (Playing && PlayTarget is { } toy)
        {
            var definition = CompanionCatalog.DecorationFor(PlayObjectId);
            var icon = CompanionArt.DecorationIcon(PlayObjectId);
            var width = definition?.Width ?? 16;
            var height = definition?.Height ?? 16;
            drawing.DrawImage(icon, SceneRect(toy.X - width / 2, toy.Y - height, width, height));
        }
        if (Editing && PlacementDecorationId is not null && _pointer is { } pointer)
        {
            var definition = CompanionCatalog.DecorationFor(PlacementDecorationId);
            if (definition is not null)
            {
                var native = ToHabitatPoint(pointer);
                var bounds = definition.Bounds(native);
                var valid = PlacementAllowed(definition, bounds);
                var destination = SceneRect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
                drawing.PushOpacity(0.65);
                drawing.DrawImage(CompanionArt.DecorationIcon(definition.Id), destination);
                drawing.Pop();
                drawing.DrawRectangle(null, new Pen(valid ? Brushes.PaleGreen : Brushes.Salmon, 1.5), destination);
            }
        }
    }

    private bool PlacementAllowed(CompanionDecorationDefinition definition, CompanionRect bounds)
    {
        var habitat = CompanionCatalog.HabitatFor(_habitatId);
        if (habitat is null || !definition.Habitats.Contains(habitat.Kind)) return false;
        var regions = definition.Surface switch
        {
            CompanionSurface.Dry => habitat.DryRegions,
            CompanionSurface.Water => habitat.WaterRegions,
            _ => habitat.DryRegions.Concat(habitat.WaterRegions).ToArray()
        };
        if (!regions.Any(x => x.Contains(bounds))) return false;
        foreach (var decoration in _decorations)
        {
            if (decoration.Id == SelectedDecorationId) continue;
            var existing = CompanionCatalog.DecorationFor(decoration.ContentId);
            if (existing is not null && existing.Bounds(new(decoration.X, decoration.Y)).Intersects(bounds)) return false;
        }
        return true;
    }

    private (double X, double Y, double ScaleX, double ScaleY) Layout()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var scale = Math.Max(0.01, Math.Min(RenderSize.Width / 320, RenderSize.Height / 160));
        // Integer zoom is used when it fits within 8% of the requested size. Otherwise a fixed,
        // nearest-neighbor destination preserves perceived size on fractional-DPI displays.
        var physicalScale = scale * dpi.DpiScaleX;
        var integer = Math.Max(1, Math.Floor(physicalScale));
        if (integer <= physicalScale && physicalScale / integer <= 1.08) scale = integer / dpi.DpiScaleX;
        var width = Math.Round(320 * scale * dpi.DpiScaleX) / dpi.DpiScaleX;
        var height = Math.Round(160 * scale * dpi.DpiScaleY) / dpi.DpiScaleY;
        var x = Math.Round((RenderSize.Width - width) / 2 * dpi.DpiScaleX) / dpi.DpiScaleX;
        var y = Math.Round((RenderSize.Height - height) / 2 * dpi.DpiScaleY) / dpi.DpiScaleY;
        return (x, y, width / 320, height / 160);
    }
}
