using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KoraIsland.Core;

public enum PetSpecies { Cat, Dog, Turtle, Fish, Unknown }
public enum HabitatKind { CozyNook, Garden, Aquarium, PondGarden, Unknown }
public enum CompanionActivity { Idle, Notice, Walking, Running, Swimming, Interacting, Settling, Resting, Leaving, Returning, Playing }
public enum CompanionSurface { Dry, Water, Either }

public readonly record struct CompanionPoint(double X, double Y)
{
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y);
    public double DistanceTo(CompanionPoint other) => Math.Sqrt((X - other.X) * (X - other.X) + (Y - other.Y) * (Y - other.Y));
    public static CompanionPoint operator +(CompanionPoint a, CompanionPoint b) => new(a.X + b.X, a.Y + b.Y);
    public static CompanionPoint operator -(CompanionPoint a, CompanionPoint b) => new(a.X - b.X, a.Y - b.Y);
    public static CompanionPoint operator *(CompanionPoint a, double scale) => new(a.X * scale, a.Y * scale);
}

public readonly record struct CompanionRect(double X, double Y, double Width, double Height)
{
    [JsonIgnore] public double Right => X + Width;
    [JsonIgnore] public double Bottom => Y + Height;
    [JsonIgnore] public CompanionPoint Center => new(X + Width / 2, Y + Height / 2);
    [JsonIgnore] public bool IsValid => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Width) && double.IsFinite(Height) && Width > 0 && Height > 0;
    public bool Contains(CompanionPoint p) => p.IsFinite && p.X >= X && p.X <= Right && p.Y >= Y && p.Y <= Bottom;
    public bool Contains(CompanionRect r) => r.IsValid && r.X >= X && r.Right <= Right && r.Y >= Y && r.Bottom <= Bottom;
    public bool Intersects(CompanionRect r) => X < r.Right && Right > r.X && Y < r.Bottom && Bottom > r.Y;
    public CompanionPoint Clamp(CompanionPoint p, double margin = 0)
    {
        margin = Math.Max(0, margin);
        return new(Math.Clamp(double.IsFinite(p.X) ? p.X : Center.X, X + Math.Min(margin, Width / 2), Right - Math.Min(margin, Width / 2)),
            Math.Clamp(double.IsFinite(p.Y) ? p.Y : Center.Y, Y + Math.Min(margin, Height / 2), Bottom - Math.Min(margin, Height / 2)));
    }
}

public sealed record CompanionSpeciesDefinition(string Id, PetSpecies Species, string Name, IReadOnlyList<string> Colors,
    double WalkSpeed, double RunSpeed, string PlayName, string DefaultName);
public sealed record CompanionStarterDecoration(string ContentId, CompanionPoint Position);
public sealed record CompanionHabitatDefinition(string Id, HabitatKind Kind, string Name,
    IReadOnlyList<CompanionRect> DryRegions, IReadOnlyList<CompanionRect> WaterRegions,
    IReadOnlyList<CompanionStarterDecoration> StarterDecorations);
public sealed record CompanionDecorationDefinition(string Id, string Name, double Width, double Height,
    CompanionSurface Surface, IReadOnlyList<HabitatKind> Habitats, string? UnlockId = null)
{
    // The sprite's baseline is its saved position, consistently across all presentations.
    public CompanionRect Bounds(CompanionPoint p) => new(p.X - Width / 2, p.Y - Height, Width, Height);
}

public static class CompanionCatalog
{
    public const double HabitatWidth = 320;
    public const double HabitatHeight = 160;
    public static IReadOnlyList<CompanionSpeciesDefinition> Species { get; } = new[]
    {
        new CompanionSpeciesDefinition("cat", PetSpecies.Cat, "Cat", new[] { "cream", "cocoa", "slate" }, 62, 105, "Yarn chase", "Mochi"),
        new CompanionSpeciesDefinition("dog", PetSpecies.Dog, "Dog", new[] { "cream", "cocoa", "slate" }, 68, 110, "Gentle fetch", "Pip"),
        new CompanionSpeciesDefinition("turtle", PetSpecies.Turtle, "Turtle", new[] { "moss", "mint", "amber" }, 18, 26, "Leaf trail", "Clover"),
        new CompanionSpeciesDefinition("fish", PetSpecies.Fish, "Fish", new[] { "coral", "gold", "pearl" }, 32, 48, "Bubble trail", "Bubbles")
    };
    public static IReadOnlyList<CompanionHabitatDefinition> Habitats { get; } = new[]
    {
        new CompanionHabitatDefinition("nook", HabitatKind.CozyNook, "Cozy nook", new[] { new CompanionRect(12, 40, 296, 108) }, Array.Empty<CompanionRect>(),
            new[] { new CompanionStarterDecoration("box", new(64, 126)), new CompanionStarterDecoration("cushion", new(160, 132)), new CompanionStarterDecoration("scratching-post", new(255, 112)) }),
        new CompanionHabitatDefinition("garden", HabitatKind.Garden, "Garden", new[] { new CompanionRect(12, 40, 296, 108) }, Array.Empty<CompanionRect>(),
            new[] { new CompanionStarterDecoration("ball", new(100, 130)), new CompanionStarterDecoration("flowers", new(250, 120)), new CompanionStarterDecoration("shade", new(54, 104)) }),
        new CompanionHabitatDefinition("aquarium", HabitatKind.Aquarium, "Aquarium", new[] { new CompanionRect(12, 10, 296, 25) }, new[] { new CompanionRect(12, 35, 296, 113) },
            new[] { new CompanionStarterDecoration("plant", new(55, 138)), new CompanionStarterDecoration("cave", new(252, 138)), new CompanionStarterDecoration("arch", new(161, 137)), new CompanionStarterDecoration("feeding-spot", new(170, 55)) }),
        new CompanionHabitatDefinition("pond", HabitatKind.PondGarden, "Pond garden", new[] { new CompanionRect(12, 18, 296, 58) }, new[] { new CompanionRect(34, 76, 252, 72) },
            new[] { new CompanionStarterDecoration("basking-rock", new(83, 70)), new CompanionStarterDecoration("lamp", new(250, 70)), new CompanionStarterDecoration("leaves", new(87, 134)), new CompanionStarterDecoration("shelter", new(170, 71)) })
    };
    private static readonly HabitatKind[] DryHabitats = { HabitatKind.CozyNook, HabitatKind.Garden, HabitatKind.Aquarium, HabitatKind.PondGarden };
    private static readonly HabitatKind[] WaterHabitats = { HabitatKind.Aquarium, HabitatKind.PondGarden };
    public static IReadOnlyList<CompanionDecorationDefinition> Decorations { get; } = new[]
    {
        new CompanionDecorationDefinition("box", "Little box", 40, 24, CompanionSurface.Dry, DryHabitats),
        new CompanionDecorationDefinition("cushion", "Cushion", 42, 14, CompanionSurface.Dry, DryHabitats),
        new CompanionDecorationDefinition("scratching-post", "Scratching post", 24, 42, CompanionSurface.Dry, new[] { HabitatKind.CozyNook, HabitatKind.Garden }),
        new CompanionDecorationDefinition("ball", "Ball", 16, 16, CompanionSurface.Dry, DryHabitats),
        new CompanionDecorationDefinition("flowers", "Flowers", 30, 30, CompanionSurface.Dry, new[] { HabitatKind.Garden, HabitatKind.PondGarden }),
        new CompanionDecorationDefinition("shade", "Shade tree", 46, 54, CompanionSurface.Dry, new[] { HabitatKind.Garden }),
        new CompanionDecorationDefinition("plant", "Water plant", 28, 52, CompanionSurface.Water, WaterHabitats),
        new CompanionDecorationDefinition("cave", "Pebble cave", 46, 32, CompanionSurface.Water, WaterHabitats),
        new CompanionDecorationDefinition("arch", "Stone arch", 42, 44, CompanionSurface.Water, WaterHabitats),
        new CompanionDecorationDefinition("feeding-spot", "Feeding spot", 22, 12, CompanionSurface.Water, WaterHabitats),
        new CompanionDecorationDefinition("basking-rock", "Basking rock", 38, 24, CompanionSurface.Dry, new[] { HabitatKind.PondGarden, HabitatKind.Garden }),
        new CompanionDecorationDefinition("lamp", "Garden lamp", 20, 42, CompanionSurface.Dry, new[] { HabitatKind.PondGarden, HabitatKind.Garden }),
        new CompanionDecorationDefinition("leaves", "Floating leaves", 32, 18, CompanionSurface.Water, WaterHabitats),
        new CompanionDecorationDefinition("shelter", "Sheltered spot", 38, 36, CompanionSurface.Dry, new[] { HabitatKind.PondGarden, HabitatKind.Garden, HabitatKind.CozyNook }),
        new CompanionDecorationDefinition("yarn", "Yarn basket", 24, 20, CompanionSurface.Dry, DryHabitats, "cat-box"),
        new CompanionDecorationDefinition("rosette", "Flower rosette", 22, 18, CompanionSurface.Dry, DryHabitats, "dog-fetch"),
        new CompanionDecorationDefinition("lotus", "Lotus flower", 26, 18, CompanionSurface.Water, WaterHabitats, "turtle-bask"),
        new CompanionDecorationDefinition("bubble-lantern", "Bubble lantern", 20, 30, CompanionSurface.Water, WaterHabitats, "fish-arch")
    };
    public static CompanionSpeciesDefinition? SpeciesFor(PetSpecies species) => Species.FirstOrDefault(x => x.Species == species);
    public static CompanionSpeciesDefinition? SpeciesFor(string id) => Species.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    public static CompanionHabitatDefinition? HabitatFor(HabitatKind kind) => Habitats.FirstOrDefault(x => x.Kind == kind);
    public static CompanionHabitatDefinition? HabitatFor(string id) => Habitats.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    public static CompanionDecorationDefinition? DecorationFor(string id) => Decorations.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    public static bool Compatible(PetSpecies species, HabitatKind kind)
    {
        var habitat = HabitatFor(kind);
        return habitat is not null && species != PetSpecies.Unknown && (species == PetSpecies.Fish ? habitat.WaterRegions.Count > 0 : species == PetSpecies.Turtle ? habitat.DryRegions.Count + habitat.WaterRegions.Count > 0 : habitat.DryRegions.Count > 0);
    }
    public static IReadOnlyList<CompanionRect> Regions(PetSpecies species, HabitatKind kind)
    {
        var habitat = HabitatFor(kind);
        if (habitat is null) return Array.Empty<CompanionRect>();
        return species switch { PetSpecies.Fish => habitat.WaterRegions, PetSpecies.Turtle => habitat.DryRegions.Concat(habitat.WaterRegions).ToArray(), PetSpecies.Cat or PetSpecies.Dog => habitat.DryRegions, _ => Array.Empty<CompanionRect>() };
    }
    public static CompanionPoint ClampToHabitat(PetSpecies species, HabitatKind kind, CompanionPoint point)
    {
        var regions = MovementRegions(species, kind);
        if (regions.Count == 0) return new(160, 120);
        if (regions.Any(x => x.Contains(point))) return point;
        return regions.Select(x => x.Clamp(point)).OrderBy(x => x.DistanceTo(point)).First();
    }
    public static IReadOnlyList<CompanionRect> MovementRegions(PetSpecies species, HabitatKind kind)
    {
        return Regions(species, kind).Select(region =>
        {
            double horizontal = species == PetSpecies.Fish ? 12 : 10;
            double top = species == PetSpecies.Fish ? region.Y + 10 : Math.Max(region.Y, species is PetSpecies.Cat or PetSpecies.Dog ? 28 : 22);
            double bottom = region.Bottom - (species == PetSpecies.Fish ? 10 : 0);
            return new CompanionRect(region.X + horizontal, Math.Min(top, bottom), region.Width - horizontal * 2, Math.Max(1, bottom - top));
        }).ToArray();
    }
}

public sealed class CompanionPersonality
{
    public double Curiosity { get; set; } = 0.5;
    public double Playfulness { get; set; } = 0.5;
    public double Sociability { get; set; } = 0.5;
}
public sealed class CompanionPet
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Companion";
    public string SpeciesId { get; set; } = "cat";
    [JsonIgnore] public PetSpecies Species { get => CompanionCatalog.SpeciesFor(SpeciesId)?.Species ?? PetSpecies.Unknown; set => SpeciesId = CompanionCatalog.SpeciesFor(value)?.Id ?? "unknown"; }
    public string ColorId { get; set; } = "cream";
    public Guid HabitatId { get; set; }
    public double Bond { get; set; }
    public CompanionPersonality Personality { get; set; } = new();
    public List<string> Favorites { get; set; } = new();
    public List<string> Discoveries { get; set; } = new();
    public DateTimeOffset AdoptedAt { get; set; }
    public DateTimeOffset LastBondAt { get; set; }
    public string BondDay { get; set; } = "";
    public double BondEarnedToday { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}
public sealed class CompanionDecoration
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ContentId { get; set; } = "box";
    public CompanionPoint Position { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}
public sealed class CompanionHabitat
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Cozy nook";
    public string KindId { get; set; } = "nook";
    [JsonIgnore] public HabitatKind Kind { get => CompanionCatalog.HabitatFor(KindId)?.Kind ?? HabitatKind.Unknown; set => KindId = CompanionCatalog.HabitatFor(value)?.Id ?? "unknown"; }
    public List<CompanionDecoration> Decorations { get; set; } = new();
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}
public sealed class CompanionMoment
{
    public string Id { get; set; } = "";
    public Guid PetId { get; set; }
    public string PetName { get; set; } = "";
    public string SpeciesId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string IllustrationId { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public string UnlockId { get; set; } = "";
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}
public sealed class CompanionSettings
{
    public bool Enabled { get; set; } = true;
    public bool ShowBesideIsland { get; set; } = true;
    public bool AutoVisits { get; set; }
    public bool Sounds { get; set; }
    public string Activity { get; set; } = "Balanced";
    public string Size { get; set; } = "Small";
    public double AllowedWidth { get; set; } = 360;
    public double AllowedHeight { get; set; } = 200;
    public Guid? PinnedHabitatId { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public void Normalize()
    {
        if (Activity is not ("Quiet" or "Balanced" or "Playful")) Activity = "Balanced";
        if (Size is not ("Small" or "Medium" or "Large")) Size = "Small";
        AllowedWidth = double.IsFinite(AllowedWidth) ? Math.Clamp(AllowedWidth, 100, 1200) : 360;
        AllowedHeight = double.IsFinite(AllowedHeight) ? Math.Clamp(AllowedHeight, 80, 800) : 200;
    }
}
public sealed class CompanionCollection
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;
    public List<CompanionPet> Pets { get; set; } = new();
    public List<CompanionHabitat> Habitats { get; set; } = new();
    public List<CompanionMoment> Moments { get; set; } = new();
    public List<string> Unlocks { get; set; } = new();
    public CompanionSettings Settings { get; set; } = new();
    public Guid? SelectedPetId { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public static CompanionCollection CreateDefault()
    {
        var value = new CompanionCollection();
        foreach (var definition in CompanionCatalog.Habitats)
            value.Habitats.Add(new() { Name = definition.Name, KindId = definition.Id, Decorations = definition.StarterDecorations.Select(x => new CompanionDecoration { ContentId = x.ContentId, Position = x.Position }).ToList() });
        return value;
    }
    public void Normalize()
    {
        Pets ??= new(); Habitats ??= new(); Moments ??= new(); Unlocks ??= new(); Settings ??= new(); Settings.Normalize();
        Pets.RemoveAll(x => x is null); Habitats.RemoveAll(x => x is null); Moments.RemoveAll(x => x is null);
        var identities = new HashSet<Guid>();
        foreach (var habitat in Habitats)
        {
            if (habitat.Id == Guid.Empty || !identities.Add(habitat.Id)) { habitat.Id = Guid.NewGuid(); identities.Add(habitat.Id); }
            habitat.Name = CleanName(habitat.Name, CompanionCatalog.HabitatFor(habitat.Kind)?.Name ?? "Saved habitat");
            habitat.KindId ??= "unknown"; habitat.Decorations ??= new(); habitat.Decorations.RemoveAll(x => x is null);
            var decorations = new HashSet<Guid>();
            foreach (var decoration in habitat.Decorations)
            {
                if (decoration.Id == Guid.Empty || !decorations.Add(decoration.Id)) { decoration.Id = Guid.NewGuid(); decorations.Add(decoration.Id); }
                decoration.ContentId ??= "unknown";
                if (!decoration.Position.IsFinite) decoration.Position = new(160, 120);
            }
        }
        foreach (var definition in CompanionCatalog.Habitats)
            if (!Habitats.Any(x => x.Kind == definition.Kind)) Habitats.Add(CreateDefault().Habitats.First(x => x.Kind == definition.Kind));
        identities.Clear();
        foreach (var pet in Pets)
        {
            if (pet.Id == Guid.Empty || !identities.Add(pet.Id)) { pet.Id = Guid.NewGuid(); identities.Add(pet.Id); }
            pet.SpeciesId ??= "unknown"; pet.ColorId ??= "cream";
            var definition = CompanionCatalog.SpeciesFor(pet.Species);
            pet.Name = CleanName(pet.Name, definition?.DefaultName ?? "Saved companion");
            pet.Bond = double.IsFinite(pet.Bond) ? Math.Clamp(pet.Bond, 0, 100) : 0;
            pet.BondEarnedToday = double.IsFinite(pet.BondEarnedToday) ? Math.Clamp(pet.BondEarnedToday, 0, 6) : 0;
            pet.Personality ??= new();
            pet.Personality.Curiosity = Unit(pet.Personality.Curiosity); pet.Personality.Playfulness = Unit(pet.Personality.Playfulness); pet.Personality.Sociability = Unit(pet.Personality.Sociability);
            pet.Favorites = (pet.Favorites ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToList();
            pet.Discoveries = (pet.Discoveries ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToList();
            if (definition is not null && !Habitats.Any(x => x.Id == pet.HabitatId && CompanionCatalog.Compatible(pet.Species, x.Kind)))
                pet.HabitatId = Habitats.First(x => CompanionCatalog.Compatible(pet.Species, x.Kind)).Id;
        }
        Unlocks = Unlocks.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToList();
        Moments = Moments.DistinctBy(x => (x.PetId, x.Id)).ToList();
        foreach (var moment in Moments)
        {
            if (!string.IsNullOrWhiteSpace(moment.UnlockId) && !Unlocks.Contains(moment.UnlockId)) Unlocks.Add(moment.UnlockId);
            var pet = Pets.FirstOrDefault(x => x.Id == moment.PetId);
            if (pet is not null && !pet.Discoveries.Contains(moment.Id)) pet.Discoveries.Add(moment.Id);
        }
        if (!Pets.Any(x => x.Id == SelectedPetId)) SelectedPetId = Pets.FirstOrDefault(x => x.Species != PetSpecies.Unknown)?.Id;
        if (!Habitats.Any(x => x.Id == Settings.PinnedHabitatId)) Settings.PinnedHabitatId = null;
        if (Version < CurrentVersion) Version = CurrentVersion;
    }
    internal static string CleanName(string? value, string fallback)
    {
        var cleaned = new string((value ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return cleaned.Length == 0 ? fallback : cleaned[..Math.Min(cleaned.Length, 32)];
    }
    private static double Unit(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0.5;
}
