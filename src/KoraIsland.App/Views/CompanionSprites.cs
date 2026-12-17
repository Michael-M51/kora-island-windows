using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

internal static class CompanionArt
{
    private static readonly Dictionary<string, BitmapSource> Images = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, BitmapSource> Frames = new(StringComparer.Ordinal);
    private static readonly string[] Rows = { "idle", "walk", "run", "notice", "interact", "settle", "rest", "stretch", "play", "turn" };

    public static BitmapSource GetPetFrame(string speciesId, string colorId, string animation, int frame)
    {
        var species = CompanionCatalog.SpeciesFor(speciesId);
        if (species is null) return Load("unknown.png");
        if (!Contains(species.Colors, colorId)) colorId = species.Colors[0];
        var row = Array.IndexOf(Rows, NormalizeAnimation(animation));
        if (row < 0) row = 0;
        frame = ((frame % 6) + 6) % 6;
        var key = $"{species.Id}/{colorId}/{row}/{frame}";
        if (Frames.TryGetValue(key, out var cached)) return cached;
        var cropped = new CroppedBitmap(Load($"Pets/{species.Id}-{colorId}.png"), new Int32Rect(frame * 32, row * 32, 32, 32));
        cropped.Freeze();
        Frames.Add(key, cropped);
        return cropped;
    }

    public static BitmapSource DecorationIcon(string contentId) => CompanionCatalog.DecorationFor(contentId) is null ? Load("unknown.png") : Load($"Decorations/{contentId}.png");
    public static BitmapSource MomentIcon(string speciesId, string discoveryId = "") => CompanionCatalog.SpeciesFor(speciesId) is null ? Load("unknown.png") : Load($"Moments/{speciesId}.png");
    public static BitmapSource HabitatImage(string kindId) => Load($"Habitats/{kindId switch { "nook" or "CozyNook" => "cozy-nook", "pond" or "PondGarden" => "pond-garden", "Aquarium" => "aquarium", "Garden" => "garden", "cozy-nook" or "pond-garden" or "aquarium" or "garden" => kindId, _ => "cozy-nook" }}.png");

    private static bool Contains(IReadOnlyList<string> values, string item)
    {
        foreach (var value in values) if (value == item) return true;
        return false;
    }

    internal static string NormalizeAnimation(string value) => value.ToLowerInvariant() switch
    {
        "walking" => "walk", "running" => "run", "swimming" => "walk", "interacting" or "fetch" or "leaf" or "bubbles" or "feed" or "arch" or "plants" => "interact",
        "settling" => "settle", "resting" or "loaf" or "bask" or "box" => "rest", "playing" or "pounce" or "hop" => "play",
        "leaving" or "returning" or "circle" => "walk", "peek" or "tilt" or "watch-mouse" or "look" or "investigate" => "notice", "fin-flick" => "turn", "stretch" => "stretch", _ => value.ToLowerInvariant()
    };

    private static BitmapSource Load(string relative)
    {
        if (Images.TryGetValue(relative, out var cached)) return cached;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.UriSource = new Uri($"pack://application:,,,/KoraIsland;component/Assets/Companions/{relative}", UriKind.Absolute);
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.EndInit();
        bitmap.Freeze();
        Images.Add(relative, bitmap);
        return bitmap;
    }
}

internal static class CompanionSprites
{
    public static void DrawPet(DrawingContext drawing, CompanionPetState pet, Rect bounds, double elapsedSeconds, bool reducedMotion, DpiScale? dpi = null)
    {
        var animation = reducedMotion ? "rest" : Animation(pet);
        var seconds = pet.AnimationSeconds;
        DrawPet(drawing, pet.Pet.SpeciesId, pet.Pet.ColorId, animation, dpi is { } scale ? Snap(bounds, scale) : bounds, pet.FacingLeft,
            reducedMotion ? 0 : FrameIndex(animation, seconds));
    }

    public static void DrawPet(DrawingContext drawing, string speciesId, string colorId, string animation, Rect bounds, bool facingLeft = false, int frame = 0)
    {
        var image = CompanionArt.GetPetFrame(speciesId, colorId, animation, frame);
        var side = Math.Min(bounds.Width, bounds.Height);
        var target = new Rect(bounds.X + (bounds.Width - side) / 2, bounds.Y + (bounds.Height - side) / 2, side, side);
        if (facingLeft) drawing.PushTransform(new ScaleTransform(-1, 1, target.X + target.Width / 2, target.Y));
        drawing.DrawImage(image, target);
        if (facingLeft) drawing.Pop();
    }

    internal static string Animation(CompanionPetState pet)
    {
        if (pet.Activity == CompanionActivity.Resting && pet.Routine == "watch-mouse") return "notice";
        if (pet.Activity == CompanionActivity.Notice && pet.Routine == "fin-flick") return "turn";
        if (pet.Activity == CompanionActivity.Interacting && !string.IsNullOrEmpty(pet.Routine))
            return CompanionArt.NormalizeAnimation(pet.Routine);
        return CompanionArt.NormalizeAnimation(pet.Activity.ToString());
    }

    internal static int FrameIndex(string animation, double seconds)
    {
        var ticks = Math.Max(0, (int)(Math.Max(0, seconds) * 10));
        return CompanionArt.NormalizeAnimation(animation) switch
        {
            // Rest and idle hold their silhouette, with one brief blink every nine seconds.
            "idle" or "rest" => ticks % 90 >= 84 ? ticks % 90 - 84 : 0,
            // A transition settles on its final pose instead of standing up each 0.6 seconds.
            "settle" or "turn" => Math.Min(5, ticks),
            "notice" => Math.Min(4, ticks),
            _ => ticks % 6
        };
    }

    internal static Rect Snap(Rect rect, DpiScale dpi) => new(
        Math.Round(rect.X * dpi.DpiScaleX) / dpi.DpiScaleX,
        Math.Round(rect.Y * dpi.DpiScaleY) / dpi.DpiScaleY,
        Math.Round(rect.Width * dpi.DpiScaleX) / dpi.DpiScaleX,
        Math.Round(rect.Height * dpi.DpiScaleY) / dpi.DpiScaleY);
}
