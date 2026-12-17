using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using KoraIsland.Core;

static class CompanionTests
{
    public static void Register(Action<string, Action> test)
    {
        void True(bool value, string message = "Expected true") { if (!value) throw new Exception(message); }
        void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}"); }
        CompanionRuntime Runtime(out CompanionClock clock, int seed = 17) { clock = new(); return new(CompanionCollection.CreateDefault(), clock, new Random(seed)); }
        void Step(CompanionRuntime runtime, CompanionClock clock, double seconds, CompanionPoint? pointer = null, double dt = 1.0 / 30)
        {
            int count = (int)Math.Ceiling(seconds / dt); for (int i = 0; i < count; i++) { var elapsed = TimeSpan.FromSeconds(Math.Min(dt, seconds - i * dt)); clock.Advance(elapsed); runtime.Tick(elapsed, pointer); }
        }
        test("companions provide all four independent adoptions with useful starter homes", () =>
        {
            var runtime = Runtime(out _); Equal(4, runtime.Collection.Habitats.Count);
            foreach (var species in new[] { PetSpecies.Cat, PetSpecies.Dog, PetSpecies.Turtle, PetSpecies.Fish }) True(runtime.Adopt(species).Species == species);
            Equal(4, runtime.States.Count); True(runtime.Collection.Habitats.All(x => x.Decorations.Count >= 3));
            True(runtime.Collection.Settings.Enabled && !runtime.Collection.Settings.AutoVisits && !runtime.Collection.Settings.Sounds); Equal("Small", runtime.Collection.Settings.Size);
        });
        test("fish require water and cats use dry ledges in mixed habitats", () =>
        {
            True(!CompanionCatalog.Compatible(PetSpecies.Fish, HabitatKind.CozyNook));
            True(!CompanionCatalog.Compatible(PetSpecies.Fish, HabitatKind.Garden));
            True(CompanionCatalog.Compatible(PetSpecies.Fish, HabitatKind.PondGarden));
            True(CompanionCatalog.Compatible(PetSpecies.Cat, HabitatKind.Aquarium));
            var runtime = Runtime(out _); var fish = runtime.Adopt(PetSpecies.Fish); var nook = runtime.Collection.Habitats.First(x => x.Kind == HabitatKind.CozyNook);
            True(!runtime.AssignHabitat(fish.Id, nook.Id)); True(!runtime.Visit(fish.Id));
        });
        test("decoration editor rejects incompatible water, bounds, overlap and locked cosmetics", () =>
        {
            var runtime = Runtime(out _); var nook = runtime.Collection.Habitats.First(x => x.Kind == HabitatKind.CozyNook); var aquarium = runtime.Collection.Habitats.First(x => x.Kind == HabitatKind.Aquarium);
            True(!runtime.PlaceDecoration(nook.Id, "plant", new(210, 100), out _));
            True(!runtime.PlaceDecoration(aquarium.Id, "plant", new(100, 30), out _));
            True(!runtime.PlaceDecoration(nook.Id, "ball", new(5, 80), out _));
            True(!runtime.PlaceDecoration(nook.Id, "box", nook.Decorations[0].Position, out _));
            True(!runtime.PlaceDecoration(nook.Id, "yarn", new(210, 100), out _));
            True(runtime.PlaceDecoration(nook.Id, "ball", new(210, 100), out _));
            var ball = nook.Decorations.Last(); True(runtime.MoveDecoration(nook.Id, ball.Id, new(210, 80), out _)); Equal(new CompanionPoint(210, 80), ball.Position);
            True(runtime.RemoveDecoration(nook.Id, ball.Id)); True(!nook.Decorations.Any(x => x.Id == ball.Id));
        });
        test("every preset starter decoration satisfies its surface and bounds", () =>
        {
            var runtime = Runtime(out _);
            foreach (var habitat in runtime.Collection.Habitats)
                foreach (var decoration in habitat.Decorations) True(runtime.MoveDecoration(habitat.Id, decoration.Id, decoration.Position, out var error), habitat.Name + " " + decoration.ContentId + " " + error);
        });
        test("pets remain on compatible land and water after sustained behavior", () =>
        {
            var runtime = Runtime(out var clock); var aquarium = runtime.Collection.Habitats.First(x => x.Kind == HabitatKind.Aquarium); var pond = runtime.Collection.Habitats.First(x => x.Kind == HabitatKind.PondGarden);
            runtime.Adopt(PetSpecies.Cat, habitatId: aquarium.Id); runtime.Adopt(PetSpecies.Dog); runtime.Adopt(PetSpecies.Fish); runtime.Adopt(PetSpecies.Turtle, habitatId: pond.Id);
            for (int i = 0; i < 2400; i++)
            {
                Step(runtime, clock, 0.1, new(150, 90), 0.1);
                foreach (var state in runtime.States) True(CompanionCatalog.Regions(state.Pet.Species, runtime.Collection.Habitats.First(x => x.Id == state.Pet.HabitatId).Kind).Any(x => x.Contains(state.Position)), state.Pet.Name + " left its surface");
            }
        });
        test("one authoritative identity survives selection, visiting and return", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Cat, "Juniper", "slate"); var state = runtime.StateFor(pet.Id)!;
            True(ReferenceEquals(pet, state.Pet)); var home = state.Position; runtime.Select(pet.Id); True(ReferenceEquals(state, runtime.SelectedState));
            True(runtime.Visit(pet.Id)); Step(runtime, clock, 1); True(ReferenceEquals(state, runtime.StateFor(pet.Id))); runtime.ReturnHome(); Step(runtime, clock, 1);
            True(ReferenceEquals(pet, runtime.Collection.Pets[0])); Equal("slate", pet.ColorId); Equal("Juniper", pet.Name); Equal(home, state.Position); True(!state.IsDesktop);
        });
        test("switching desktop visitors never duplicates or strands the former visitor", () =>
        {
            var runtime = Runtime(out _); var cat = runtime.Adopt(PetSpecies.Cat); var dog = runtime.Adopt(PetSpecies.Dog);
            True(runtime.Visit(cat.Id)); True(runtime.Visit(dog.Id)); Equal(dog.Id, runtime.DesktopVisitorId); Equal(1, runtime.States.Count(x => x.IsDesktop)); True(!runtime.StateFor(cat.Id)!.IsDesktop);
            Equal(2, runtime.Collection.Pets.Count);
        });
        test("following notices before movement, caps speed and stops with comfortable clearance", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Cat); True(runtime.SetFollow(pet.Id, true)); var state = runtime.StateFor(pet.Id)!; var pointer = new CompanionPoint(345, 90);
            Step(runtime, clock, 0.8, pointer); var afterLeaving = state.Position; Step(runtime, clock, 0.35, pointer); Equal(afterLeaving, state.Position);
            double maxSpeed = 0;
            for (int i = 0; i < 300; i++) { Step(runtime, clock, 1.0 / 30, pointer); maxSpeed = Math.Max(maxSpeed, state.Velocity.DistanceTo(default)); }
            True(maxSpeed <= 105.001); True(maxSpeed > 30); True(state.Position.DistanceTo(pointer) >= CompanionRuntime.FollowStopDistance - 0.1); True(state.Position.DistanceTo(pointer) <= CompanionRuntime.FollowStopDistance + 1);
            var stopped = state.Position; Step(runtime, clock, 1, new(pointer.X + 3, pointer.Y)); Equal(stopped, state.Position);
        });
        test("following turtle speed is deliberately slower than the cat", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Turtle); True(runtime.SetFollow(pet.Id, true)); var state = runtime.StateFor(pet.Id)!;
            double max = 0; for (int i = 0; i < 300; i++) { Step(runtime, clock, 1.0 / 30, new(345, 100)); max = Math.Max(max, state.Velocity.DistanceTo(default)); }
            True(max is > 5 and <= 18.001);
        });
        test("steady following acceleration and braking stay bounded", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Dog); runtime.SetFollow(pet.Id, true); var state = runtime.StateFor(pet.Id)!; var previous = state.Velocity;
            const double dt = 1.0 / 30;
            for (int i = 0; i < 300; i++)
            {
                Step(runtime, clock, dt, new(345, 100)); double acceleration = state.Velocity.DistanceTo(previous) / dt;
                True(acceleration <= 140.01, "Following acceleration reached " + acceleration.ToString("F2")); previous = state.Velocity;
            }
        });
        test("following movement is elapsed-time based across render rates", () =>
        {
            var first = Runtime(out var firstClock); var second = Runtime(out var secondClock); var a = first.Adopt(PetSpecies.Dog); var b = second.Adopt(PetSpecies.Dog);
            first.SetFollow(a.Id, true); second.SetFollow(b.Id, true); Step(first, firstClock, 3, new(345, 110), 1.0 / 30); Step(second, secondClock, 3, new(345, 110), 1.0 / 60);
            True(first.StateFor(a.Id)!.Position.DistanceTo(second.StateFor(b.Id)!.Position) < 3);
        });
        test("large cursor jumps pause following without teleporting or chasing across boundaries", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Dog); runtime.SetFollow(pet.Id, true); var state = runtime.StateFor(pet.Id)!;
            Step(runtime, clock, 4, new(345, 100)); var before = state.Position; Step(runtime, clock, 1.5, new(20, 150)); Equal(before, state.Position);
            Step(runtime, clock, 1, new(1000, 150)); Equal(before, state.Position); True(runtime.Following);
        });
        test("suppression freezes state and restarts follow with a reaction delay", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Cat); runtime.SetFollow(pet.Id, true); Step(runtime, clock, 3, new(345, 100)); var state = runtime.StateFor(pet.Id)!;
            var before = state.Position; var animation = state.AnimationSeconds; runtime.Suppressed = true; Step(runtime, clock, 60, new(20, 180)); Equal(before, state.Position); Equal(animation, state.AnimationSeconds); True(runtime.Following);
            runtime.Suppressed = false; Step(runtime, clock, 0.35, new(20, 180)); Equal(before, state.Position);
        });
        test("fish follow remains in water without creating a desktop visitor", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Fish); True(runtime.SetFollow(pet.Id, true)); Step(runtime, clock, 8, new(280, 110));
            True(runtime.DesktopVisitorId is null); var state = runtime.StateFor(pet.Id)!; True(!state.IsDesktop);
            var habitat = runtime.Collection.Habitats.First(x => x.Id == pet.HabitatId); True(CompanionCatalog.HabitatFor(habitat.Kind)!.WaterRegions.Any(x => x.Contains(state.Position)));
        });
        test("reduced motion, hide and disabled feature preserve a resting companion", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Cat); runtime.SetFollow(pet.Id, true); runtime.ReducedMotion = true;
            True(!runtime.Following && !runtime.PlayMode && runtime.DesktopVisitorId is null); True(!runtime.Visit(pet.Id)); True(!runtime.StartPlay(pet.Id));
            var state = runtime.StateFor(pet.Id)!; var at = state.Position; Step(runtime, clock, 30, new(250, 120)); Equal(at, state.Position); Equal(CompanionActivity.Resting, state.Activity);
            runtime.ReducedMotion = false; runtime.HideForNow(); True(!runtime.SetFollow(pet.Id, true)); runtime.Reveal(); True(runtime.Visit(pet.Id));
            runtime.Collection.Settings.Enabled = false; runtime.ApplySettings(); True(runtime.DesktopVisitorId is null); True(!runtime.SetFollow(pet.Id, true));
        });
        test("automatic visits obey opt-in, quiet mode and a fifteen-minute cooldown", () =>
        {
            var runtime = Runtime(out var clock); runtime.Adopt(PetSpecies.Dog); Step(runtime, clock, 901, dt: 0.25); True(runtime.DesktopVisitorId is null);
            runtime.Collection.Settings.AutoVisits = true; runtime.Collection.Settings.Activity = "Quiet"; runtime.ApplySettings(); Step(runtime, clock, 901, dt: 0.25); True(runtime.DesktopVisitorId is null);
            runtime.Collection.Settings.Activity = "Balanced"; runtime.ApplySettings(); Step(runtime, clock, 899, dt: 0.25); True(runtime.DesktopVisitorId is null);
            Step(runtime, clock, 2, dt: 0.25); True(runtime.DesktopVisitorId is not null); Step(runtime, clock, 47, dt: 0.25); True(runtime.DesktopVisitorId is null);
            True(runtime.AutomaticVisitSecondsRemaining > 850);
        });
        test("optional play lasts thirty seconds and exits with a species discovery", () =>
        {
            foreach (var species in CompanionCatalog.Species.Select(x => x.Species))
            {
                var runtime = Runtime(out var clock); var pet = runtime.Adopt(species); True(runtime.StartPlay(pet.Id)); True(runtime.PlayTarget is not null);
                Step(runtime, clock, 29); True(runtime.PlayMode); Step(runtime, clock, 2); True(!runtime.PlayMode); True(pet.Discoveries.Count > 0);
                True(runtime.StartPlay(pet.Id)); runtime.StopPlay(); True(!runtime.PlayMode);
            }
        });
        test("play expiry without reaching a toy cannot invent a discovery", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Cat); runtime.Collection.Settings.Activity = "Quiet"; runtime.ApplySettings(); runtime.StartPlay(pet.Id);
            for (int i = 0; i < 900; i++)
            {
                // Move the toy to the farther end before each step, so contact never happens.
                var state = runtime.StateFor(pet.Id)!; runtime.SetPlayTarget(new(state.Position.X < 160 ? 296 : 24, state.Position.Y < 95 ? 146 : 42));
                Step(runtime, clock, 1.0 / 30);
            }
            Step(runtime, clock, 0.1); True(!runtime.PlayMode); Equal(0, pet.Discoveries.Count); Equal(0, runtime.Collection.Moments.Count); Equal(0.0, pet.Bond);
        });
        test("a stationary play pointer allows settling rather than repeated pouncing", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Cat); runtime.StartPlay(pet.Id); var state = runtime.StateFor(pet.Id)!; var target = state.Position + new CompanionPoint(20, 0); int restingFrames = 0;
            for (int i = 0; i < 180; i++) { runtime.SetPlayTarget(target); Step(runtime, clock, 1.0 / 30); if (state.Activity == CompanionActivity.Settling) restingFrames++; }
            True(restingFrames >= 15, "Play should include a brief rest after contact"); Equal(1, runtime.Collection.Moments.Count(x => x.Id == "cat-pounce"));
        });
        test("positive greetings stay visible during optional play before movement resumes", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Dog); runtime.StartPlay(pet.Id); runtime.Pet(pet.Id); var state = runtime.StateFor(pet.Id)!; var before = state.Position;
            Step(runtime, clock, 1); Equal(CompanionActivity.Interacting, state.Activity); Equal("tilt", state.Routine); Equal(before, state.Position); True(runtime.PlayMode);
        });
        test("feeding fish gathers compatible residents at the feeding spot", () =>
        {
            var runtime = Runtime(out var clock); var fish = runtime.Adopt(PetSpecies.Fish); var other = runtime.Adopt(PetSpecies.Fish); runtime.Collection.Settings.Activity = "Quiet"; runtime.ApplySettings();
            True(runtime.Feed(fish.Id)); Step(runtime, clock, 15);
            True(fish.Discoveries.Contains("fish-feeding")); True(other.Discoveries.Contains("fish-feeding"));
            var spot = runtime.Collection.Habitats.First(x => x.Id == fish.HabitatId).Decorations.First(x => x.ContentId == "feeding-spot");
            True(runtime.StateFor(fish.Id)!.Position.DistanceTo(spot.Position) < 25); True(runtime.StateFor(other.Id)!.Position.DistanceTo(spot.Position) < 25);
        });
        test("feeding intentionally interrupts play so a fish can finish its snack", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Fish); runtime.StartPlay(pet.Id); runtime.Feed(pet.Id); True(!runtime.PlayMode);
            Step(runtime, clock, 15); True(pet.Discoveries.Contains("fish-feeding"));
        });
        test("inviting a pet during a greeting clears the old home routine and can follow", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Dog); runtime.Pet(pet.Id); runtime.SetFollow(pet.Id, true); var state = runtime.StateFor(pet.Id)!; var before = state.Position;
            Step(runtime, clock, 4, new(345, 100)); True(state.Position.DistanceTo(before) > 20); True(runtime.Following);
        });
        test("petting pauses explicit following for a greeting and then resumes the same mode", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Cat); runtime.SetFollow(pet.Id, true); Step(runtime, clock, 3, new(345, 100)); runtime.Pet(pet.Id); var state = runtime.StateFor(pet.Id)!; var before = state.Position;
            Step(runtime, clock, 1, new(20, 160)); Equal(before, state.Position); Equal("stretch", state.Routine); True(runtime.Following);
            Step(runtime, clock, 4, new(20, 160)); True(runtime.Following); True(state.Position.DistanceTo(before) > 10);
        });
        test("objects produce completed discoveries for every species through real behavior", () =>
        {
            foreach (var (species, content, discovery) in new[] { (PetSpecies.Cat, "box", "cat-box"), (PetSpecies.Dog, "ball", "dog-fetch"), (PetSpecies.Turtle, "basking-rock", "turtle-bask"), (PetSpecies.Fish, "arch", "fish-arch") })
            {
                var runtime = Runtime(out var clock); var pet = runtime.Adopt(species); var habitat = runtime.Collection.Habitats.First(x => x.Id == pet.HabitatId);
                habitat.Decorations.RemoveAll(x => x.ContentId != content); runtime.Collection.Settings.Activity = "Playful"; runtime.ApplySettings(); Step(runtime, clock, 240, dt: 0.1);
                True(pet.Discoveries.Contains(discovery), species + " never completed " + content); Equal(1, runtime.Collection.Moments.Count(x => x.Id == discovery));
            }
        });
        test("changing selection preserves explicit follow while play belongs to one pet", () =>
        {
            var runtime = Runtime(out _); var cat = runtime.Adopt(PetSpecies.Cat); var dog = runtime.Adopt(PetSpecies.Dog); runtime.SetFollow(cat.Id, true); runtime.Select(dog.Id);
            Equal(cat.Id, runtime.FollowingPetId); True(runtime.Following); runtime.StartPlay(dog.Id); Equal(dog.Id, runtime.PlayingPetId); True(runtime.DesktopVisitorId is null); True(!runtime.Following);
            runtime.Select(cat.Id); True(!runtime.PlayMode);
        });
        test("unknown preserved pets remain selectable and renameable without a renderer state", () =>
        {
            var collection = CompanionCollection.CreateDefault(); var pet = new CompanionPet { SpeciesId = "future-bird", Name = "New friend" }; collection.Pets.Add(pet); var runtime = new CompanionRuntime(collection);
            True(runtime.Select(pet.Id)); Equal(pet.Id, collection.SelectedPetId); True(runtime.SelectedState is null); True(runtime.Rename(pet.Id, "Preserved friend")); Equal("Preserved friend", pet.Name); True(!runtime.StartPlay(pet.Id));
        });
        test("play dragging requires explicit mode and clamps to the allowed region", () =>
        {
            var runtime = Runtime(out _); var pet = runtime.Adopt(PetSpecies.Cat); True(!runtime.MovePlayingPet(pet.Id, new(500, 500)));
            runtime.Visit(pet.Id); runtime.StartPlay(pet.Id); True(runtime.MovePlayingPet(pet.Id, new(500, 500))); var position = runtime.StateFor(pet.Id)!.Position;
            True(position.X <= 344 && position.Y <= 184); runtime.StopPlay(); True(!runtime.MovePlayingPet(pet.Id, new(100, 100)));
        });
        test("bond never falls through absence and passive time alone adds no bond", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Dog); runtime.Pet(pet.Id); double initial = pet.Bond; True(initial > 0);
            runtime.HideForNow(); clock.Advance(TimeSpan.FromDays(30)); runtime.Tick(TimeSpan.FromDays(30)); Equal(initial, pet.Bond);
            runtime.Reveal(); runtime.Collection.Settings.Activity = "Quiet"; runtime.ApplySettings(); Step(runtime, clock, 7200, dt: 0.25); Equal(initial, pet.Bond);
        });
        test("positive interactions have a persisted daily bond cap and a cooldown", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Cat);
            for (int i = 0; i < 100; i++) { runtime.Pet(pet.Id); clock.Advance(TimeSpan.FromSeconds(8)); }
            True(pet.Bond <= 6.00001); double before = pet.Bond; runtime.Pet(pet.Id); Equal(before, pet.Bond);
            clock.Advance(TimeSpan.FromDays(1)); runtime.Pet(pet.Id); True(pet.Bond > before);
        });
        test("discoveries are species-validated, recorded once and unlock one shared decoration", () =>
        {
            var runtime = Runtime(out _); var pet = runtime.Adopt(PetSpecies.Cat); True(!runtime.RecordDiscovery(pet.Id, "fish-arch"));
            True(runtime.RecordDiscovery(pet.Id, "cat-box")); True(!runtime.RecordDiscovery(pet.Id, "cat-box")); True(runtime.RecordDiscovery(pet.Id, "cat-cushion"));
            Equal(2, pet.Discoveries.Count); Equal(2, runtime.Collection.Moments.Count); Equal(1, runtime.Collection.Unlocks.Count);
            var nook = runtime.Collection.Habitats.First(x => x.Id == pet.HabitatId); True(runtime.PlaceDecoration(nook.Id, "yarn", new(210, 100), out _));
        });
        test("display changes clamp negative-coordinate visitors and clear velocity", () =>
        {
            var runtime = Runtime(out var clock); var pet = runtime.Adopt(PetSpecies.Dog); runtime.SetDesktopRegion(new(-500, -100, 400, 200)); runtime.SetFollow(pet.Id, true);
            Step(runtime, clock, 3, new(-140, 50)); runtime.SetDesktopRegion(new(-900, -300, 180, 120)); var state = runtime.StateFor(pet.Id)!;
            True(new CompanionRect(-900, -300, 180, 120).Contains(state.Position)); Equal(default(CompanionPoint), state.Velocity);
        });
        test("collection normalization preserves unknown pets, layouts and content IDs", () =>
        {
            var collection = CompanionCollection.CreateDefault(); var pet = new CompanionPet { SpeciesId = "future-bird", Name = "Saved pal", Bond = 12, ColorId = "future-color", HabitatId = Guid.NewGuid() }; collection.Pets.Add(pet);
            collection.Habitats[0].Decorations.Add(new() { ContentId = "future-toy", Position = new(150, 120) }); collection.Normalize();
            Equal(1, collection.Pets.Count); Equal("future-bird", collection.Pets[0].SpeciesId); Equal(12.0, collection.Pets[0].Bond); True(collection.Habitats[0].Decorations.Any(x => x.ContentId == "future-toy"));
        });
        test("companion saves persist identity personality layouts favorites and unlocks", () =>
        {
            using var folder = new TempFolder(); var store = new CompanionStore(Path.Combine(folder.Path, "companions.json")); var runtime = Runtime(out _); var pet = runtime.Adopt(PetSpecies.Turtle, "Fern", "mint");
            pet.Favorites.Add("leaves"); runtime.RecordDiscovery(pet.Id, "turtle-bask"); runtime.Collection.Settings.PinnedHabitatId = pet.HabitatId;
            True(store.Save(runtime.Collection)); var loaded = store.Load(); True(!loaded.ReadOnly && !loaded.Recovered); var saved = loaded.Collection.Pets.Single();
            Equal(pet.Id, saved.Id); Equal("Fern", saved.Name); Equal("mint", saved.ColorId); Equal(pet.Personality.Curiosity, saved.Personality.Curiosity); True(saved.Favorites.Contains("leaves")); True(saved.Discoveries.Contains("turtle-bask")); True(loaded.Collection.Unlocks.Contains("turtle-bask"));
            Equal(pet.HabitatId, loaded.Collection.Settings.PinnedHabitatId); Equal(0, Directory.GetFiles(folder.Path, "*.tmp").Length);
        });
        test("damaged current companion save recovers a backup and preserves damaged bytes", () =>
        {
            using var folder = new TempFolder(); string path = Path.Combine(folder.Path, "companions.json"); var store = new CompanionStore(path); var runtime = Runtime(out _); var pet = runtime.Adopt(PetSpecies.Cat, "Original");
            store.Save(runtime.Collection); pet.Name = "Newer"; store.Save(runtime.Collection); File.WriteAllText(path, "{broken"); var loaded = store.Load();
            True(loaded.Recovered && !loaded.ReadOnly); Equal("Original", loaded.Collection.Pets.Single().Name); True(Directory.GetFiles(folder.Path, "*.invalid-*").Length == 1); True(store.Save(loaded.Collection));
        });
        test("unsupported newer companion saves remain byte-for-byte untouched", () =>
        {
            using var folder = new TempFolder(); string path = Path.Combine(folder.Path, "companions.json"); string bytes = "{\"Version\":99,\"Pets\":[{\"Name\":\"Future\",\"SpeciesId\":\"future-cat\"}],\"futureFlag\":true}"; File.WriteAllText(path, bytes);
            var store = new CompanionStore(path); var loaded = store.Load(); True(loaded.ReadOnly); Equal("Future", loaded.Collection.Pets.Single().Name); True(!store.Save(CompanionCollection.CreateDefault())); Equal(bytes, File.ReadAllText(path));
            True(!new CompanionStore(path).Save(CompanionCollection.CreateDefault())); Equal(bytes, File.ReadAllText(path));
        });
        test("unrecoverable companion corruption is preserved and cannot be overwritten by defaults", () =>
        {
            using var folder = new TempFolder(); string path = Path.Combine(folder.Path, "companions.json"); File.WriteAllText(path, "null"); var store = new CompanionStore(path); var loaded = store.Load();
            True(loaded.ReadOnly && loaded.Recovered); True(!store.Save(loaded.Collection)); True(Directory.GetFiles(folder.Path, "*.invalid-*").Length == 1);
        });
        test("legacy companion species and colors migrate without removing original files", () =>
        {
            using var folder = new TempFolder(); string legacy = Path.Combine(folder.Path, "pets.json"); Guid identity = Guid.NewGuid(); File.WriteAllText(legacy, $"[{{\"Id\":\"{identity}\",\"Name\":\"Old Pip\",\"species\":\"dog\",\"color\":\"cocoa\",\"Bond\":8}}]");
            var store = new CompanionStore(Path.Combine(folder.Path, "companions.json")); var result = store.Load(); Equal(identity, result.Collection.Pets.Single().Id); Equal(PetSpecies.Dog, result.Collection.Pets.Single().Species); Equal("cocoa", result.Collection.Pets.Single().ColorId); Equal(8.0, result.Collection.Pets.Single().Bond);
            True(File.Exists(legacy)); True(store.Save(result.Collection)); True(File.Exists(legacy));
        });
        test("concurrent companion writes serialize across store instances and retain valid backup", () =>
        {
            using var folder = new TempFolder(); string path = Path.Combine(folder.Path, "companions.json"); var first = new CompanionStore(path); var second = new CompanionStore(path);
            var one = Runtime(out _).Collection; var two = Runtime(out _).Collection; one.Settings.Size = "Medium"; two.Settings.Size = "Large";
            var tasks = Enumerable.Range(0, 12).Select(i => Task.Run(() => (i % 2 == 0 ? first : second).Save(i % 2 == 0 ? one : two))).ToArray(); True(Task.WaitAll(tasks, TimeSpan.FromSeconds(10))); True(tasks.All(x => x.Result));
            True(!first.Load().Recovered); True(!new CompanionStore(path + ".backup").Load().Recovered); Equal(0, Directory.GetFiles(folder.Path, "*.tmp").Length);
        });
        test("an oversized companion save is preserved without allocating an unbounded collection", () =>
        {
            using var folder = new TempFolder(); string path = Path.Combine(folder.Path, "companions.json"); File.WriteAllText(path, new string(' ', 4 * 1024 * 1024 + 1));
            var result = new CompanionStore(path).Load(); True(result.Recovered && result.ReadOnly); True(Directory.GetFiles(folder.Path, "*.invalid-*").Length == 1);
        });
    }
    private sealed class CompanionClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan elapsed) => _now += elapsed;
    }
}
