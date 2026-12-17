using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KoraIsland.Core;

public sealed class CompanionPetState
{
    public CompanionPet Pet { get; }
    public CompanionPoint Position { get; internal set; }
    public CompanionPoint HomePosition { get; internal set; }
    public CompanionPoint Velocity { get; internal set; }
    public CompanionActivity Activity { get; internal set; } = CompanionActivity.Resting;
    public string Routine { get; internal set; } = "rest";
    public bool FacingLeft { get; internal set; }
    public double AnimationSeconds { get; internal set; }
    public double ActivitySeconds { get; internal set; }
    public bool IsDesktop { get; internal set; }
    public Guid? TargetDecorationId { get; internal set; }
    public string Mood => Activity is CompanionActivity.Resting or CompanionActivity.Settling ? "Sleepy" : Activity is CompanionActivity.Notice or CompanionActivity.Interacting ? "Curious" : Activity is CompanionActivity.Running or CompanionActivity.Playing ? "Playful" : "Relaxed";
    internal CompanionPoint? Target;
    internal double DecisionIn;
    internal double ActivityRemaining;
    internal double CuriosityCooldown;
    internal bool BriefCuriosity;
    internal double CuriosityRemaining;
    internal int ObjectPhase;
    internal CompanionPoint InteractionCenter;
    internal CompanionPoint FetchOrigin;
    internal bool ManualRoutine;
    internal string? CompletionDiscovery;
    internal CompanionPetState(CompanionPet pet, CompanionPoint position) { Pet = pet; Position = position; HomePosition = position; }
}

/// <summary>One state object per saved identity, shared by the compact, habitat and desktop presentations.</summary>
public sealed class CompanionRuntime
{
    public const double FollowClearance = 26;
    public const double SpriteRadius = 16;
    public const double FollowStopDistance = FollowClearance + SpriteRadius;
    public const double FollowReactionSeconds = 0.45;
    public const double CursorJumpDistance = 220;
    public const double AutomaticVisitCooldownSeconds = 15 * 60;
    public const double AutomaticVisitDurationSeconds = 45;
    private readonly List<CompanionPetState> _states = new();
    private readonly TimeProvider _clock;
    private readonly Random _random;
    private CompanionRect _desktopRegion = new(0, 0, 360, 200);
    private bool _suppressed;
    private bool _reducedMotion;
    private Guid? _followingPetId;
    private Guid? _playPetId;
    private CompanionPoint? _lastPointer;
    private double _followWait = FollowReactionSeconds;
    private bool _followStopped = true;
    private double _followElapsed;
    private double _autoVisitIn = AutomaticVisitCooldownSeconds;
    private double _visitRemaining = double.PositiveInfinity;
    private double _playTargetIn;
    private CompanionPoint _playOrigin;
    private bool _playCarrying;
    private bool _playTargetReached;
    private int _playContacts;
    private CompanionPoint? _guidedPlayTarget;
    private string _lastActivitySetting;
    public CompanionCollection Collection { get; }
    public IReadOnlyList<CompanionPetState> States => _states;
    public Guid? DesktopVisitorId { get; private set; }
    public CompanionPetState? SelectedState => StateFor(Collection.SelectedPetId ?? Guid.Empty);
    public bool Following => _followingPetId is not null;
    public bool PlayMode => _playPetId is not null;
    public Guid? FollowingPetId => _followingPetId;
    public Guid? PlayingPetId => _playPetId;
    public bool Hidden { get; private set; }
    public CompanionPoint? PlayTarget { get; private set; }
    public double PlaySecondsRemaining { get; private set; }
    public double AutomaticVisitSecondsRemaining => _autoVisitIn;
    public event Action? Changed;
    public bool Suppressed
    {
        get => _suppressed;
        set { if (_suppressed == value) return; _suppressed = value; ResetFollow(); foreach (var state in _states) state.Velocity = default; }
    }
    public bool ReducedMotion
    {
        get => _reducedMotion;
        set { if (_reducedMotion == value) return; _reducedMotion = value; if (value) { _followingPetId = null; StopPlay(); ReturnImmediately(); SettleAll(); } ResetFollow(); }
    }
    public CompanionRuntime(CompanionCollection collection, TimeProvider? clock = null, Random? random = null)
    {
        Collection = collection ?? throw new ArgumentNullException(nameof(collection)); Collection.Normalize();
        _clock = clock ?? TimeProvider.System; _random = random ?? new Random(); _lastActivitySetting = Collection.Settings.Activity;
        foreach (var pet in Collection.Pets.Where(x => x.Species != PetSpecies.Unknown)) AddState(pet);
        ApplySettings();
    }
    public CompanionPetState? StateFor(Guid id) => _states.FirstOrDefault(x => x.Pet.Id == id);
    public void ApplySettings()
    {
        Collection.Settings.Normalize();
        if (!Collection.Settings.Enabled || Hidden || ReducedMotion) { _followingPetId = null; StopPlay(); ReturnImmediately(); SettleAll(); }
        if (_lastActivitySetting != Collection.Settings.Activity)
        {
            _lastActivitySetting = Collection.Settings.Activity;
            if (_lastActivitySetting == "Quiet" && !Following && !PlayMode) { ReturnImmediately(); SettleAll(); }
            _autoVisitIn = Math.Max(_autoVisitIn, AutomaticVisitCooldownSeconds);
        }
    }
    public CompanionPet Adopt(PetSpecies species, string? name = null, string? colorId = null, Guid? habitatId = null)
    {
        var definition = CompanionCatalog.SpeciesFor(species) ?? throw new ArgumentException("Choose a supported species.", nameof(species));
        if (Collection.Pets.Count >= 24) throw new InvalidOperationException("This home already has 24 companions.");
        var habitat = Collection.Habitats.FirstOrDefault(x => x.Id == habitatId && CompanionCatalog.Compatible(species, x.Kind))
            ?? Collection.Habitats.First(x => x.Kind == (species == PetSpecies.Fish ? HabitatKind.Aquarium : species == PetSpecies.Turtle ? HabitatKind.PondGarden : species == PetSpecies.Dog ? HabitatKind.Garden : HabitatKind.CozyNook));
        var pet = new CompanionPet
        {
            SpeciesId = definition.Id, Name = CompanionCollection.CleanName(name, definition.DefaultName),
            ColorId = definition.Colors.Contains(colorId ?? "") ? colorId! : definition.Colors[0], HabitatId = habitat.Id,
            AdoptedAt = _clock.GetUtcNow(), Personality = new() { Curiosity = 0.25 + _random.NextDouble() * 0.6, Playfulness = 0.25 + _random.NextDouble() * 0.6, Sociability = 0.25 + _random.NextDouble() * 0.6 }
        };
        Collection.Pets.Add(pet); Collection.SelectedPetId = pet.Id; AddState(pet); Changed?.Invoke(); return pet;
    }
    public bool Rename(Guid id, string name)
    {
        var pet = Collection.Pets.FirstOrDefault(x => x.Id == id); if (pet is null || string.IsNullOrWhiteSpace(name)) return false;
        pet.Name = CompanionCollection.CleanName(name, pet.Name); Changed?.Invoke(); return true;
    }
    public bool Select(Guid id)
    {
        if (!Collection.Pets.Any(x => x.Id == id)) return false;
        if (Collection.SelectedPetId != id) StopPlay();
        Collection.SelectedPetId = id; Changed?.Invoke(); return true;
    }
    public bool AssignHabitat(Guid petId, Guid habitatId)
    {
        var state = StateFor(petId); var habitat = Collection.Habitats.FirstOrDefault(x => x.Id == habitatId);
        if (state is null || habitat is null || !CompanionCatalog.Compatible(state.Pet.Species, habitat.Kind)) return false;
        if (DesktopVisitorId == petId) ReturnImmediately();
        if (_followingPetId == petId) _followingPetId = null; if (_playPetId == petId) StopPlay();
        state.Pet.HabitatId = habitat.Id; state.Position = HomePoint(state.Pet); state.HomePosition = state.Position;
        ClearObject(state); SetActivity(state, CompanionActivity.Settling, "settle", 1.1);
        Changed?.Invoke(); return true;
    }
    public bool Visit(Guid id)
    {
        var state = StateFor(id);
        if (!CanMove || state is null || state.Pet.Species == PetSpecies.Fish) return false;
        if (DesktopVisitorId == id && state.Activity != CompanionActivity.Returning) return true;
        ReturnImmediately(); state.HomePosition = state.Position; state.IsDesktop = true; DesktopVisitorId = id;
        state.Position = _desktopRegion.Clamp(new(_desktopRegion.Center.X, _desktopRegion.Y + 26), SpriteRadius);
        ClearObject(state); state.Velocity = default;
        SetActivity(state, CompanionActivity.Leaving, "leave", 0.8); _visitRemaining = double.PositiveInfinity;
        _autoVisitIn = AutomaticVisitCooldownSeconds; ResetFollow(); return true;
    }
    public void ReturnHome()
    {
        _followingPetId = null; StopPlay(); ResetFollow(); _autoVisitIn = AutomaticVisitCooldownSeconds;
        _visitRemaining = double.PositiveInfinity;
        var state = StateFor(DesktopVisitorId ?? Guid.Empty); if (state is null) return;
        if (!CanMove) { ReturnImmediately(); return; }
        ClearObject(state); state.Velocity = default;
        SetActivity(state, CompanionActivity.Returning, "return", 0.8);
    }
    public bool SetFollow(Guid id, bool enabled)
    {
        if (!enabled) { _followingPetId = null; ResetFollow(); return true; }
        var state = StateFor(id); if (!CanMove || state is null) return false;
        StopPlay();
        if (state.Pet.Species != PetSpecies.Fish && !Visit(id)) return false;
        if (state.Pet.Species == PetSpecies.Fish) ReturnImmediately();
        _followingPetId = id; ClearObject(state); ResetFollow(); return true;
    }
    public bool StartPlay(Guid id)
    {
        var state = StateFor(id); if (!CanMove || state is null) return false;
        _followingPetId = null; StopPlay();
        if (DesktopVisitorId is not null && DesktopVisitorId != id) ReturnImmediately();
        _playPetId = id; PlaySecondsRemaining = 30; _playContacts = 0; _playOrigin = state.Position; _playCarrying = false; _playTargetReached = false; _guidedPlayTarget = null;
        _playTargetIn = 0; ClearObject(state);
        SetActivity(state, CompanionActivity.Notice, state.Pet.Species switch { PetSpecies.Dog => "tilt", PetSpecies.Turtle => "peek", PetSpecies.Fish => "bubbles", _ => "pounce" }, 0.5);
        ChoosePlayTarget(state); return true;
    }
    public void StopPlay()
    {
        var state = StateFor(_playPetId ?? Guid.Empty);
        _playPetId = null; PlayTarget = null; PlaySecondsRemaining = 0;
        _playCarrying = false;
        _guidedPlayTarget = null;
        if (state is not null) { ClearObject(state); state.Velocity = default; SetActivity(state, CompanionActivity.Settling, "settle", 1); }
    }
    public bool SetPlayTarget(CompanionPoint point)
    {
        var state = StateFor(_playPetId ?? Guid.Empty); if (state is null || !CanMove || !point.IsFinite) return false;
        if (_playCarrying) return false;
        var target = Clamp(state, point);
        if (_guidedPlayTarget is { } previous && previous.DistanceTo(target) < 4) return true;
        _guidedPlayTarget = target; PlayTarget = target; state.Target = PlayTarget; _playTargetReached = false; _playTargetIn = 4; return true;
    }
    public bool MovePlayingPet(Guid id, CompanionPoint point)
    {
        var state = StateFor(id); if (state is null || _playPetId != id || !CanMove || !point.IsFinite) return false;
        state.Position = Clamp(state, point); if (!state.IsDesktop) state.HomePosition = state.Position;
        state.Velocity = default; return true;
    }
    public bool Pet(Guid id)
    {
        var state = StateFor(id); if (state is null || !Collection.Settings.Enabled || Hidden || Suppressed) return false;
        ClearObject(state);
        state.ManualRoutine = true;
        SetActivity(state, CompanionActivity.Interacting, state.Pet.Species switch { PetSpecies.Cat => "stretch", PetSpecies.Dog => "tilt", PetSpecies.Turtle => "peek", _ => "bubbles" }, 2.5);
        Reward(state.Pet, 0.2); return true;
    }
    public bool Feed(Guid id)
    {
        var state = StateFor(id); if (state is null || !Collection.Settings.Enabled || Hidden || Suppressed) return false;
        if (_playPetId == id) StopPlay();
        ClearObject(state);
        state.ManualRoutine = true;
        var habitat = Collection.Habitats.First(x => x.Id == state.Pet.HabitatId);
        var feedingSpot = state.Pet.Species == PetSpecies.Fish ? habitat.Decorations.FirstOrDefault(x => x.ContentId == "feeding-spot") : null;
        if (feedingSpot is not null && !ReducedMotion)
        {
            int index = 0;
            foreach (var fish in _states.Where(x => x.Pet.Species == PetSpecies.Fish && x.Pet.HabitatId == habitat.Id))
            {
                ClearObject(fish); fish.ManualRoutine = true; fish.TargetDecorationId = feedingSpot.Id; fish.CompletionDiscovery = "fish-feeding";
                fish.Target = Clamp(fish, feedingSpot.Position + new CompanionPoint((index++ % 3 - 1) * 16, 8));
                SetActivity(fish, CompanionActivity.Notice, "feed", 0.5);
            }
        }
        else
        {
            SetActivity(state, CompanionActivity.Interacting, "feed", 3);
            if (state.Pet.Species == PetSpecies.Fish) state.CompletionDiscovery = "fish-feeding";
        }
        Reward(state.Pet, 0.2); return true;
    }
    public void HideForNow() { Hidden = true; _followingPetId = null; StopPlay(); ReturnImmediately(); SettleAll(); }
    public void Reveal() { Hidden = false; ResetFollow(); ApplySettings(); }
    public void SetDesktopRegion(CompanionRect region)
    {
        if (!region.IsValid || region.Width < SpriteRadius * 2 || region.Height < SpriteRadius * 2) { ReturnImmediately(); return; }
        if (_desktopRegion == region) return;
        _desktopRegion = region;
        var visitor = StateFor(DesktopVisitorId ?? Guid.Empty);
        if (visitor is not null) { visitor.Position = region.Clamp(visitor.Position, SpriteRadius); visitor.Velocity = default; visitor.Target = null; SetActivity(visitor, CompanionActivity.Notice, "look", 0.7); }
        ResetFollow();
    }
    public bool PlaceDecoration(Guid habitatId, string contentId, CompanionPoint position, out string error)
    {
        var habitat = Collection.Habitats.FirstOrDefault(x => x.Id == habitatId);
        var definition = CompanionCatalog.DecorationFor(contentId);
        if (habitat is null || definition is null) { error = "Choose a known decoration and habitat."; return false; }
        if (habitat.Decorations.Count >= 32) { error = "This habitat already has 32 decorations."; return false; }
        if (!ValidateDecoration(habitat, definition, position, null, out error)) return false;
        habitat.Decorations.Add(new() { ContentId = definition.Id, Position = position }); Changed?.Invoke(); return true;
    }
    public bool MoveDecoration(Guid habitatId, Guid decorationId, CompanionPoint position, out string error)
    {
        var habitat = Collection.Habitats.FirstOrDefault(x => x.Id == habitatId); var decoration = habitat?.Decorations.FirstOrDefault(x => x.Id == decorationId);
        var definition = decoration is null ? null : CompanionCatalog.DecorationFor(decoration.ContentId);
        if (habitat is null || decoration is null || definition is null) { error = "Choose a known decoration."; return false; }
        if (!ValidateDecoration(habitat, definition, position, decorationId, out error)) return false;
        decoration.Position = position; Changed?.Invoke(); return true;
    }
    public bool RemoveDecoration(Guid habitatId, Guid decorationId)
    {
        var habitat = Collection.Habitats.FirstOrDefault(x => x.Id == habitatId);
        if (habitat is null || habitat.Decorations.RemoveAll(x => x.Id == decorationId) == 0) return false;
        foreach (var state in _states.Where(x => x.TargetDecorationId == decorationId)) { state.Target = null; state.TargetDecorationId = null; state.CompletionDiscovery = null; SetActivity(state, CompanionActivity.Settling, "settle", 1); }
        Changed?.Invoke(); return true;
    }
    public bool ValidatePlacement(Guid habitatId, string contentId, CompanionPoint position, out string error)
    {
        var habitat = Collection.Habitats.FirstOrDefault(x => x.Id == habitatId); var definition = CompanionCatalog.DecorationFor(contentId);
        if (habitat is null || definition is null) { error = "Choose a known decoration and habitat."; return false; }
        return ValidateDecoration(habitat, definition, position, null, out error);
    }
    public void Tick(TimeSpan elapsed, CompanionPoint? pointer = null)
    {
        if (!Collection.Settings.Enabled || Hidden || Suppressed) return;
        double seconds = Math.Clamp(elapsed.TotalSeconds, 0, 0.25); if (!double.IsFinite(seconds) || seconds == 0) return;
        if (ReducedMotion) { SettleAll(); return; }
        if (pointer is { IsFinite: false }) pointer = null;
        _autoVisitIn = Math.Max(0, _autoVisitIn - seconds);
        if (DesktopVisitorId is not null && !Following && !PlayMode && double.IsFinite(_visitRemaining))
        {
            _visitRemaining -= seconds; if (_visitRemaining <= 0) ReturnHome();
        }
        if (Collection.Settings.AutoVisits && Collection.Settings.Activity != "Quiet" && DesktopVisitorId is null && !PlayMode && !Following && _autoVisitIn <= 0)
        {
            var candidates = _states.Where(x => x.Pet.Species is PetSpecies.Cat or PetSpecies.Dog or PetSpecies.Turtle).ToArray();
            if (candidates.Length > 0 && Visit(candidates[_random.Next(candidates.Length)].Pet.Id)) _visitRemaining = AutomaticVisitDurationSeconds;
            else _autoVisitIn = AutomaticVisitCooldownSeconds;
        }
        if (PlayMode)
        {
            PlaySecondsRemaining -= seconds; _playTargetIn -= seconds;
            var playing = StateFor(_playPetId!.Value);
            if (playing is not null && _playTargetIn <= 0) ChoosePlayTarget(playing);
            if (PlaySecondsRemaining <= 0)
            {
                if (playing is not null && _playContacts > 0) Reward(playing.Pet, 0.7);
                StopPlay();
            }
        }
        foreach (var state in _states)
        {
            state.AnimationSeconds += seconds; state.ActivitySeconds += seconds;
            state.CuriosityCooldown = Math.Max(0, state.CuriosityCooldown - seconds); state.DecisionIn -= seconds;
            if (state.Activity is CompanionActivity.Leaving or CompanionActivity.Returning)
            {
                state.ActivityRemaining -= seconds;
                if (state.ActivityRemaining <= 0)
                {
                    if (state.Activity == CompanionActivity.Returning) ReturnImmediately();
                    else SetActivity(state, CompanionActivity.Notice, state.Pet.Species == PetSpecies.Dog ? "tilt" : state.Pet.Species == PetSpecies.Turtle ? "peek" : "look", 0.7);
                }
                continue;
            }
            if (_followingPetId == state.Pet.Id && !state.ManualRoutine) { TickFollow(state, seconds, pointer); continue; }
            if (_playPetId == state.Pet.Id) { TickPlay(state, seconds); continue; }
            TickRoutine(state, seconds, pointer);
            if (!state.IsDesktop) state.HomePosition = state.Position;
        }
    }
    public bool RecordDiscovery(Guid petId, string discoveryId)
    {
        var pet = Collection.Pets.FirstOrDefault(x => x.Id == petId);
        var discovery = Discovery(discoveryId);
        if (pet is null || discovery is null || discovery.Value.Species != pet.Species || pet.Discoveries.Contains(discoveryId)) return false;
        pet.Discoveries.Add(discoveryId);
        Collection.Moments.Add(new() { Id = discoveryId, PetId = pet.Id, PetName = pet.Name, SpeciesId = pet.SpeciesId, Title = discovery.Value.Title, Description = discovery.Value.Description.Replace("{pet}", pet.Name, StringComparison.Ordinal), IllustrationId = pet.SpeciesId, At = _clock.GetUtcNow(), UnlockId = discovery.Value.Unlock });
        if (!Collection.Unlocks.Contains(discovery.Value.Unlock)) Collection.Unlocks.Add(discovery.Value.Unlock);
        Reward(pet, 0.5); Changed?.Invoke(); return true;
    }
    private bool CanMove => Collection.Settings.Enabled && !Hidden && !Suppressed && !ReducedMotion;
    private void AddState(CompanionPet pet)
    {
        var state = new CompanionPetState(pet, HomePoint(pet)) { DecisionIn = 2 + _random.NextDouble() * 3 };
        state.Routine = pet.Species switch { PetSpecies.Cat => "loaf", PetSpecies.Turtle => "bask", PetSpecies.Fish => "glide", _ => "rest" };
        _states.Add(state);
    }
    private CompanionPoint HomePoint(CompanionPet pet)
    {
        var habitat = Collection.Habitats.First(x => x.Id == pet.HabitatId); var regions = CompanionCatalog.MovementRegions(pet.Species, habitat.Kind);
        var region = regions[0]; return region.Clamp(new(90 + _states.Count(x => x.Pet.HabitatId == habitat.Id) * 30 % 150, region.Center.Y + 10), 6);
    }
    private CompanionPoint Clamp(CompanionPetState state, CompanionPoint point) => state.IsDesktop ? _desktopRegion.Clamp(point, SpriteRadius) : CompanionCatalog.ClampToHabitat(state.Pet.Species, Collection.Habitats.First(x => x.Id == state.Pet.HabitatId).Kind, point);
    private bool Contains(CompanionPetState state, CompanionPoint point) => state.IsDesktop ? _desktopRegion.Contains(point) : CompanionCatalog.MovementRegions(state.Pet.Species, Collection.Habitats.First(x => x.Id == state.Pet.HabitatId).Kind).Any(x => x.Contains(point));
    private void ReturnImmediately()
    {
        var visitor = StateFor(DesktopVisitorId ?? Guid.Empty);
        if (visitor is not null) { visitor.IsDesktop = false; visitor.Position = ClampHome(visitor); ClearObject(visitor); visitor.Velocity = default; SetActivity(visitor, CompanionActivity.Settling, "settle", 1.2); }
        DesktopVisitorId = null; _visitRemaining = double.PositiveInfinity;
        if (_followingPetId == visitor?.Pet.Id) _followingPetId = null;
        ResetFollow();
    }
    private CompanionPoint ClampHome(CompanionPetState state) => CompanionCatalog.ClampToHabitat(state.Pet.Species, Collection.Habitats.First(x => x.Id == state.Pet.HabitatId).Kind, state.HomePosition);
    private void ResetFollow() { _lastPointer = null; _followWait = FollowReactionSeconds; _followStopped = true; _followElapsed = 0; }
    private void SettleAll()
    {
        foreach (var state in _states) { state.Velocity = default; ClearObject(state); state.Activity = CompanionActivity.Resting; state.Routine = state.Pet.Species switch { PetSpecies.Cat => "loaf", PetSpecies.Turtle => "bask", PetSpecies.Fish => "glide", _ => "rest" }; }
    }
    private static void SetActivity(CompanionPetState state, CompanionActivity activity, string routine, double duration)
    {
        if (state.Activity != activity || state.Routine != routine) { state.ActivitySeconds = 0; state.AnimationSeconds = 0; }
        state.Activity = activity; state.Routine = routine; state.ActivityRemaining = duration;
    }
    private void TickFollow(CompanionPetState state, double seconds, CompanionPoint? pointer)
    {
        if (pointer is null || !Contains(state, pointer.Value))
        {
            state.Velocity = default; _lastPointer = null; _followWait = FollowReactionSeconds; _followStopped = true;
            SetActivity(state, CompanionActivity.Resting, "watch-mouse", 1); return;
        }
        var point = pointer.Value;
        if (_lastPointer is { } previous && previous.DistanceTo(point) > CursorJumpDistance)
        {
            _followWait = 2; _followStopped = true; state.Velocity = default;
        }
        _lastPointer = point; _followElapsed += seconds;
        state.FacingLeft = point.X < state.Position.X;
        if (_followWait > 0) { _followWait -= seconds; state.Velocity = default; SetActivity(state, CompanionActivity.Notice, state.Pet.Species == PetSpecies.Dog ? "tilt" : state.Pet.Species == PetSpecies.Turtle ? "peek" : "watch-mouse", _followWait); return; }
        double distance = state.Position.DistanceTo(point);
        if (distance <= FollowStopDistance + 0.2 || (_followStopped && distance <= FollowStopDistance + 10))
        {
            Brake(state, seconds); _followStopped = true;
            SetActivity(state, state.Velocity.DistanceTo(default) > 1 ? CompanionActivity.Walking : distance < FollowStopDistance + 1 ? CompanionActivity.Settling : CompanionActivity.Resting, "watch-mouse", 1); return;
        }
        _followStopped = false;
        var definition = CompanionCatalog.SpeciesFor(state.Pet.Species)!;
        bool trot = state.Pet.Species is PetSpecies.Cat or PetSpecies.Dog && Collection.Settings.Activity != "Quiet" && distance is > 85 and < 190 && _followElapsed % 20 is > 16 and < 18;
        MoveToward(state, point, seconds, trot ? definition.RunSpeed : definition.WalkSpeed, FollowStopDistance);
        SetActivity(state, state.Pet.Species == PetSpecies.Fish ? CompanionActivity.Swimming : trot ? CompanionActivity.Running : CompanionActivity.Walking, "follow", 1);
    }
    private void MoveToward(CompanionPetState state, CompanionPoint target, double seconds, double maxSpeed, double stoppingDistance = 0)
    {
        var offset = target - state.Position; double distance = offset.DistanceTo(default);
        if (distance <= stoppingDistance + 0.1) { Brake(state, seconds); return; }
        double acceleration = Acceleration(state);
        double remaining = Math.Max(0, distance - stoppingDistance);
        // Include a frame of braking distance so discrete rendering does not overshoot and abruptly zero velocity.
        double lead = acceleration * seconds;
        double desiredSpeed = Math.Min(maxSpeed, Math.Max(0, Math.Sqrt(2 * acceleration * remaining + lead * lead) - lead));
        var desired = offset * (desiredSpeed / distance); var change = desired - state.Velocity;
        double changeLength = change.DistanceTo(default);
        state.Velocity = changeLength <= acceleration * seconds ? desired : state.Velocity + change * (acceleration * seconds / changeLength);
        var step = state.Velocity * seconds; double stepLength = step.DistanceTo(default);
        if (stepLength > remaining) step *= remaining / stepLength;
        var candidate = Clamp(state, state.Position + step);
        if (!MovementSegmentAllowed(state, state.Position, candidate)) { state.Velocity = default; state.Target = null; return; }
        state.Position = candidate; if (Math.Abs(state.Velocity.X) > 0.5) state.FacingLeft = state.Velocity.X < 0;
    }
    private static double Acceleration(CompanionPetState state) => state.Pet.Species == PetSpecies.Turtle ? 40 : state.Pet.Species == PetSpecies.Fish ? 75 : 140;
    private static void Brake(CompanionPetState state, double seconds)
    {
        double speed = state.Velocity.DistanceTo(default); double reduction = Acceleration(state) * seconds;
        state.Velocity = speed <= reduction ? default : state.Velocity * ((speed - reduction) / speed);
    }
    private bool MovementSegmentAllowed(CompanionPetState state, CompanionPoint start, CompanionPoint end)
    {
        // Sample the short movement step so diagonal paths cannot cut across water or the pond's outer bank.
        for (int i = 1; i <= 4; i++) if (!Contains(state, start + (end - start) * (i / 4.0))) return false;
        return true;
    }
    private void TickPlay(CompanionPetState state, double seconds)
    {
        if (state.Activity is CompanionActivity.Notice or CompanionActivity.Interacting && state.ActivityRemaining > 0) { state.ActivityRemaining -= seconds; return; }
        if (_playTargetReached && !_playCarrying) { Brake(state, seconds); SetActivity(state, CompanionActivity.Settling, "settle", 1); return; }
        if (PlayTarget is not { } visibleTarget) return;
        var target = _playCarrying ? _playOrigin : visibleTarget;
        var definition = CompanionCatalog.SpeciesFor(state.Pet.Species)!;
        MoveToward(state, target, seconds, state.Pet.Species is PetSpecies.Cat or PetSpecies.Dog ? definition.RunSpeed * 0.85 : definition.WalkSpeed);
        if (state.Position.DistanceTo(target) < 5)
        {
            if (state.Pet.Species == PetSpecies.Dog && !_playCarrying && !_playTargetReached)
            {
                _playCarrying = true; _playTargetReached = true; _playTargetIn = 60; SetActivity(state, CompanionActivity.Interacting, "fetch", 0.7); return;
            }
            if (!_playTargetReached || _playCarrying)
            {
                _playContacts++; _playTargetReached = true; _playCarrying = false;
                RecordDiscovery(state.Pet.Id, state.Pet.Species switch { PetSpecies.Cat => "cat-pounce", PetSpecies.Dog => "dog-fetch", PetSpecies.Turtle => "turtle-trail", _ => "fish-bubbles" });
            }
            SetActivity(state, CompanionActivity.Interacting, state.Pet.Species switch { PetSpecies.Cat => "pounce", PetSpecies.Dog => "fetch", PetSpecies.Turtle => "leaf", _ => "bubbles" }, 1);
            _playTargetIn = Math.Min(_playTargetIn, 2);
        }
        else SetActivity(state, MovementActivity(state, state.Pet.Species is PetSpecies.Cat or PetSpecies.Dog), state.Pet.Species == PetSpecies.Dog ? _playCarrying ? "fetch-carry" : "fetch" : "play", 1);
    }
    private void ChoosePlayTarget(CompanionPetState state)
    {
        if (_playCarrying) return;
        var target = RandomPoint(state); var offset = target - state.Position; double distance = offset.DistanceTo(default);
        double maximum = state.Pet.Species == PetSpecies.Turtle ? 42 : state.Pet.Species == PetSpecies.Fish ? 75 : 110;
        PlayTarget = Clamp(state, distance > maximum ? state.Position + offset * (maximum / distance) : target);
        _playTargetReached = false; state.Target = PlayTarget; _playTargetIn = state.Pet.Species == PetSpecies.Turtle ? 7 : 4;
    }
    private void TickRoutine(CompanionPetState state, double seconds, CompanionPoint? pointer)
    {
        if (Collection.Settings.Activity == "Quiet" && !state.ManualRoutine)
        {
            if (state.Activity == CompanionActivity.Interacting && state.ActivityRemaining > 0) { state.ActivityRemaining -= seconds; if (state.ActivityRemaining <= 0) CompleteInteraction(state); }
            else { state.Velocity = default; state.Activity = CompanionActivity.Resting; state.Routine = state.Pet.Species == PetSpecies.Cat ? "loaf" : "rest"; }
            return;
        }
        state.ActivityRemaining -= seconds;
        if (state.BriefCuriosity) state.CuriosityRemaining -= seconds;
        if (state.Activity == CompanionActivity.Interacting && state.Routine == "circle")
            state.Position = Clamp(state, state.InteractionCenter + new CompanionPoint(Math.Cos(state.ActivitySeconds * 2.2) * 6, Math.Sin(state.ActivitySeconds * 2.2) * 4));
        if (state.Activity == CompanionActivity.Interacting && state.ActivityRemaining <= 0 && state.ObjectPhase == 1 && state.TargetDecorationId is { } phaseObject)
        {
            var decoration = Collection.Habitats.First(x => x.Id == state.Pet.HabitatId).Decorations.FirstOrDefault(x => x.Id == phaseObject);
            if (decoration is not null)
            {
                state.ObjectPhase = 2;
                state.Target = state.Pet.Species == PetSpecies.Dog ? state.FetchOrigin : Clamp(state, decoration.Position + new CompanionPoint(24, -18));
                SetActivity(state, MovementActivity(state, state.Pet.Species == PetSpecies.Dog), state.Pet.Species == PetSpecies.Dog ? "fetch-carry" : "arch", 30); return;
            }
        }
        if (state.Activity is CompanionActivity.Interacting or CompanionActivity.Settling && state.ActivityRemaining <= 0)
        {
            if (state.Activity == CompanionActivity.Interacting) CompleteInteraction(state);
            SetActivity(state, CompanionActivity.Resting, state.Pet.Species == PetSpecies.Cat ? "loaf" : "rest", 3 + _random.NextDouble() * 6); state.DecisionIn = state.ActivityRemaining; return;
        }
        if (state.Activity == CompanionActivity.Notice && state.ActivityRemaining > 0) { state.Velocity = default; return; }
        if (state.Target is { } target)
        {
            var definition = CompanionCatalog.SpeciesFor(state.Pet.Species)!;
            if (state.BriefCuriosity && state.CuriosityRemaining <= 0) { state.Target = null; state.BriefCuriosity = false; SetActivity(state, CompanionActivity.Settling, "settle", 1); return; }
            bool running = state.Pet.Species is PetSpecies.Cat or PetSpecies.Dog && state.Routine is "fetch" or "fetch-carry" or "pounce";
            MoveToward(state, target, seconds, running ? definition.RunSpeed : definition.WalkSpeed * 0.7, state.BriefCuriosity ? FollowStopDistance : 0);
            if (state.Position.DistanceTo(target) <= (state.BriefCuriosity ? FollowStopDistance + 2 : 4))
            {
                state.Target = null; state.Velocity = default;
                if (state.TargetDecorationId is not null) { state.InteractionCenter = state.Position; SetActivity(state, CompanionActivity.Interacting, state.Routine, state.ObjectPhase == 1 ? 0.7 : 3.5); }
                else SetActivity(state, CompanionActivity.Settling, state.Pet.Species == PetSpecies.Cat ? "loaf" : state.Pet.Species == PetSpecies.Dog ? "circle" : "settle", 1.4);
            }
            else SetActivity(state, MovementActivity(state, running), state.Routine, Math.Max(0.1, state.ActivityRemaining));
            return;
        }
        if (state.DecisionIn > 0 || state.ActivityRemaining > 0 && state.Activity != CompanionActivity.Resting) return;
        state.DecisionIn = 2.5 + _random.NextDouble() * 2;
        double cursorChance = state.Pet.Personality.Curiosity * (Collection.Settings.Activity == "Playful" ? 0.35 : 0.16);
        if (pointer is { } cursor && state.CuriosityCooldown <= 0 && (state.IsDesktop || state == SelectedState) && Contains(state, cursor) && state.Position.DistanceTo(cursor) is > 50 and < 180 && _random.NextDouble() < cursorChance)
        {
            state.CuriosityCooldown = 35 + _random.NextDouble() * 30;
            SetActivity(state, CompanionActivity.Notice, state.Pet.Species == PetSpecies.Dog ? "tilt" : state.Pet.Species == PetSpecies.Turtle ? "peek" : "watch-mouse", 1);
            state.FacingLeft = cursor.X < state.Position.X;
            if (_random.NextDouble() < 0.5 + state.Pet.Personality.Sociability * 0.15) { state.Target = Clamp(state, cursor); state.BriefCuriosity = true; state.CuriosityRemaining = 5; }
            return;
        }
        double activityChance = Collection.Settings.Activity == "Playful" ? 0.7 : 0.4;
        if (_random.NextDouble() > activityChance) { SetActivity(state, CompanionActivity.Resting, state.Pet.Species == PetSpecies.Cat ? "loaf" : "rest", 4); return; }
        if (!state.IsDesktop && _random.NextDouble() < 0.7 && ChooseObject(state)) return;
        state.TargetDecorationId = null; state.CompletionDiscovery = null;
        if (state.Pet.Species == PetSpecies.Cat && _random.NextDouble() < 0.22) { SetActivity(state, CompanionActivity.Interacting, "stretch", 3); return; }
        state.Target = RandomPoint(state);
        SetActivity(state, CompanionActivity.Notice, state.Pet.Species == PetSpecies.Dog ? "tilt" : state.Pet.Species == PetSpecies.Turtle ? "peek" : state.Pet.Species == PetSpecies.Fish ? "fin-flick" : "look", 0.8);
        state.ActivityRemaining = 0.8;
    }
    private bool ChooseObject(CompanionPetState state)
    {
        var habitat = Collection.Habitats.First(x => x.Id == state.Pet.HabitatId);
        var candidates = habitat.Decorations.Where(x => CompanionCatalog.DecorationFor(x.ContentId) is { } definition &&
            (state.Pet.Species == PetSpecies.Fish ? definition.Surface != CompanionSurface.Dry : state.Pet.Species is PetSpecies.Cat or PetSpecies.Dog ? definition.Surface != CompanionSurface.Water : true)).ToArray();
        if (candidates.Length == 0) return false;
        var favorites = candidates.Where(x => state.Pet.Favorites.Contains(x.ContentId)).ToArray();
        var decoration = favorites.Length > 0 && _random.NextDouble() < 0.6 ? favorites[_random.Next(favorites.Length)] : candidates[_random.Next(candidates.Length)];
        state.TargetDecorationId = decoration.Id;
        var (routine, discovery) = ObjectRoutine(state.Pet.Species, decoration.ContentId);
        state.Routine = routine; state.CompletionDiscovery = discovery; state.BriefCuriosity = false; state.ObjectPhase = 0;
        state.FetchOrigin = state.Position;
        if (routine == "fetch" || routine == "arch") state.ObjectPhase = 1;
        state.Target = Clamp(state, routine == "arch" ? decoration.Position + new CompanionPoint(-24, -18) : decoration.Position);
        SetActivity(state, CompanionActivity.Notice, routine, 0.7); return true;
    }
    private static (string Routine, string? Discovery) ObjectRoutine(PetSpecies species, string content) => species switch
    {
        PetSpecies.Cat when content == "box" => ("box", "cat-box"),
        PetSpecies.Cat when content is "cushion" or "shelter" => ("loaf", "cat-cushion"),
        PetSpecies.Cat when content is "ball" or "yarn" => ("pounce", "cat-pounce"),
        PetSpecies.Cat => ("stretch", null),
        PetSpecies.Dog when content == "ball" => ("fetch", "dog-fetch"),
        PetSpecies.Dog when content is "cushion" or "shelter" => ("circle", "dog-rest"),
        PetSpecies.Dog => ("investigate", null),
        PetSpecies.Turtle when content is "basking-rock" or "lamp" => ("bask", "turtle-bask"),
        PetSpecies.Turtle when content is "leaves" or "flowers" => ("leaf", "turtle-leaf"),
        PetSpecies.Turtle => ("peek", null),
        PetSpecies.Fish when content == "arch" => ("arch", "fish-arch"),
        PetSpecies.Fish when content == "feeding-spot" => ("feed", "fish-feeding"),
        PetSpecies.Fish when content is "plant" or "lotus" => ("plants", "fish-plants"),
        PetSpecies.Fish => ("bubbles", null),
        _ => ("look", null)
    };
    private CompanionPoint RandomPoint(CompanionPetState state)
    {
        if (state.IsDesktop) return _desktopRegion.Clamp(new(_desktopRegion.X + _random.NextDouble() * _desktopRegion.Width, _desktopRegion.Y + _random.NextDouble() * _desktopRegion.Height), SpriteRadius);
        var habitat = Collection.Habitats.First(x => x.Id == state.Pet.HabitatId); var regions = CompanionCatalog.MovementRegions(state.Pet.Species, habitat.Kind);
        // Choose the current connected region; turtles cross between touching land and water through valid steps.
        var region = regions.FirstOrDefault(x => x.Contains(state.Position)); if (!region.IsValid) region = regions[0];
        return region.Clamp(new(region.X + _random.NextDouble() * region.Width, region.Y + _random.NextDouble() * region.Height), 8);
    }
    private void CompleteInteraction(CompanionPetState state)
    {
        if (state.CompletionDiscovery is { } discovery) RecordDiscovery(state.Pet.Id, discovery);
        if (state.TargetDecorationId is { } id)
        {
            var decoration = Collection.Habitats.First(x => x.Id == state.Pet.HabitatId).Decorations.FirstOrDefault(x => x.Id == id);
            if (decoration is not null && !state.Pet.Favorites.Contains(decoration.ContentId)) { state.Pet.Favorites.Add(decoration.ContentId); Changed?.Invoke(); }
        }
        state.TargetDecorationId = null; state.CompletionDiscovery = null; state.Target = null; state.BriefCuriosity = false; state.ObjectPhase = 0; state.ManualRoutine = false;
        if (_followingPetId == state.Pet.Id) ResetFollow();
    }
    private static void ClearObject(CompanionPetState state)
    {
        state.Target = null; state.TargetDecorationId = null; state.CompletionDiscovery = null; state.ObjectPhase = 0; state.BriefCuriosity = false; state.ManualRoutine = false;
    }
    private CompanionActivity MovementActivity(CompanionPetState state, bool running)
    {
        var habitat = Collection.Habitats.First(x => x.Id == state.Pet.HabitatId);
        bool swimming = !state.IsDesktop && (state.Pet.Species == PetSpecies.Fish || state.Pet.Species == PetSpecies.Turtle && CompanionCatalog.HabitatFor(habitat.Kind)!.WaterRegions.Any(x => x.Contains(state.Position)));
        return swimming ? CompanionActivity.Swimming : running ? CompanionActivity.Running : CompanionActivity.Walking;
    }
    private void Reward(CompanionPet pet, double amount)
    {
        var now = _clock.GetUtcNow(); string day = now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (pet.BondDay != day) { pet.BondDay = day; pet.BondEarnedToday = 0; }
        if (now - pet.LastBondAt < TimeSpan.FromSeconds(8)) return;
        amount = Math.Min(amount, Math.Min(6 - pet.BondEarnedToday, 100 - pet.Bond)); if (amount <= 0) return;
        pet.Bond += amount; pet.BondEarnedToday += amount; pet.LastBondAt = now; Changed?.Invoke();
    }
    private bool ValidateDecoration(CompanionHabitat habitat, CompanionDecorationDefinition definition, CompanionPoint position, Guid? ignored, out string error)
    {
        if (!position.IsFinite) { error = "Place the decoration inside the habitat."; return false; }
        if (!definition.Habitats.Contains(habitat.Kind)) { error = "This decoration belongs in a different habitat."; return false; }
        if (definition.UnlockId is not null && !Collection.Unlocks.Contains(definition.UnlockId)) { error = "Discover this decoration in Moments first."; return false; }
        var habitatDefinition = CompanionCatalog.HabitatFor(habitat.Kind)!;
        var regions = definition.Surface == CompanionSurface.Water ? habitatDefinition.WaterRegions : definition.Surface == CompanionSurface.Dry ? habitatDefinition.DryRegions : habitatDefinition.DryRegions.Concat(habitatDefinition.WaterRegions).ToArray();
        var bounds = definition.Bounds(position);
        if (!regions.Any(x => x.Contains(bounds))) { error = definition.Surface == CompanionSurface.Water ? "Place the whole decoration in water." : "Place the whole decoration on dry ground."; return false; }
        if (habitat.Decorations.Any(x => x.Id != ignored && CompanionCatalog.DecorationFor(x.ContentId) is { } other && other.Bounds(x.Position).Intersects(bounds))) { error = "Leave a little room between decorations."; return false; }
        error = ""; return true;
    }
    private static (PetSpecies Species, string Title, string Description, string Unlock)? Discovery(string id) => id switch
    {
        "cat-box" => (PetSpecies.Cat, "A box of one's own", "{pet} tried the little box and decided it was just right.", "cat-box"),
        "cat-cushion" => (PetSpecies.Cat, "The perfect loaf", "{pet} tucked tiny paws onto a soft resting spot.", "cat-box"),
        "cat-pounce" => (PetSpecies.Cat, "Tiny hunter", "{pet} watched, wiggled, and made a little pounce.", "cat-box"),
        "dog-fetch" => (PetSpecies.Dog, "First fetch", "{pet} brought a toy back with a happy little trot.", "dog-fetch"),
        "dog-rest" => (PetSpecies.Dog, "One more circle", "{pet} circled the resting spot before curling up.", "dog-fetch"),
        "turtle-bask" => (PetSpecies.Turtle, "A warm little spot", "{pet} stretched a tiny neck on the basking rock.", "turtle-bask"),
        "turtle-leaf" => (PetSpecies.Turtle, "Leaf inspector", "{pet} took time to investigate a fresh leaf.", "turtle-bask"),
        "turtle-trail" => (PetSpecies.Turtle, "A patient explorer", "{pet} followed the short leaf trail at a comfortable pace.", "turtle-bask"),
        "fish-arch" => (PetSpecies.Fish, "Through the arch", "{pet} found a new route through the stone arch.", "fish-arch"),
        "fish-plants" => (PetSpecies.Fish, "Among the plants", "{pet} explored the quiet green corner of the water.", "fish-arch"),
        "fish-feeding" => (PetSpecies.Fish, "Dinner gathering", "{pet} glided over to the feeding spot.", "fish-arch"),
        "fish-bubbles" => (PetSpecies.Fish, "A trail of bubbles", "{pet} followed the bubbles with a graceful fin flick.", "fish-arch"),
        _ => null
    };
}
