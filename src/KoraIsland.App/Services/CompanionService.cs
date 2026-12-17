using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Media;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using KoraIsland.App.Platform;
using KoraIsland.App.Views;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

internal sealed class CompanionService : IDisposable
{
    private readonly AppController _app;
    private readonly CompanionStore _store;
    private readonly DispatcherTimer _frame, _save;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<CompanionScene, Guid> _scenes = new();
    private bool _readOnly;
    private Task _writes = Task.CompletedTask;
    private Window? _island;
    private CompanionVisitorWindow? _visitor;
    private CompanionHabitatWindow? _pinned;
    private CompanionPlayToyWindow? _toy;
    private TimeSpan _lastTick;
    private double _originX, _originY, _scale = 1, _lastDisplays, _lastSound;
    private bool _disposed, _dirty, _globalHidden, _draggingFiles;
    private bool _renderHook;
    private bool _lastHasPresentation;
    private (Guid? Visitor, bool Following, bool Playing, bool Hidden) _lastRuntime;
    private (bool Hidden, bool Suppressed, bool Reduced) _lastEnvironment;
    private int _momentCount;
    private double _lastReview;
    private int _reviewFrames;
    private string _status = "Adopt a companion to give this little home a resident.";
    public CompanionCollection Collection { get; }
    public CompanionCollection State => Collection;
    public CompanionRuntime Runtime { get; }
    public bool ReducedMotion => _app.Settings.ReducedMotion || !SystemParameters.ClientAreaAnimation;
    public bool Following => Runtime.FollowingPetId is not null && Runtime.FollowingPetId == Collection.SelectedPetId;
    public bool Playing => Runtime.PlayMode;
    public bool Hidden => Runtime.Hidden;
    public bool Pinned => Collection.Settings.PinnedHabitatId.HasValue;
    public bool ReadOnly => _readOnly;
    public bool Enabled => _app.Settings.CompanionsEnabled;
    internal bool IsClosing => _disposed || _app.IsExiting;
    public string Status => _status;
    public event Action? Changed;
    public event Action? Frame;
    public double ElapsedSeconds => _clock.Elapsed.TotalSeconds;
    public double DisplayScale => _scale;
    public bool Suppressed => Runtime.Suppressed || _globalHidden;

    public CompanionService(AppController app, Dispatcher dispatcher)
    {
        _app = app;
        _store = new(Path.Combine(AppLog.DataDirectory, "companions.json"));
        var loaded = _store.Load();
        Collection = loaded.Collection;
        Collection.Settings.Enabled = Enabled;
        if (Collection.Pets.Count > 0) _status = "Your companions and homes are saved on this PC.";
        _readOnly = loaded.ReadOnly;
        if (!string.IsNullOrWhiteSpace(loaded.Message)) _status = loaded.Message;
        Runtime = new(Collection);
        _momentCount = Collection.Moments.Count;
        Runtime.Changed += OnPersistentChange;
        _frame = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(1000.0 / 30) };
        _frame.Tick += Tick;
        _save = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(650) };
        _save.Tick += (_, _) => { _save.Stop(); QueueSave(); };
        SystemParameters.StaticPropertyChanged += SystemSettingsChanged;
    }

    public void AttachIsland(Window window) { _island = window; UpdateEnvironment(); }
    private void SystemSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    { if (!_disposed) _app.Companions.UpdateEnvironment(); }
    public void AttachScene(CompanionScene scene, Guid habitatId)
    {
        if (!_scenes.ContainsKey(scene)) scene.IsVisibleChanged += SceneVisibility;
        _scenes[scene] = habitatId; DrawScene(scene, habitatId); UpdateEnvironment();
    }
    public void DetachScene(CompanionScene scene)
    { _scenes.Remove(scene); scene.IsVisibleChanged -= SceneVisibility; UpdateEnvironment(); }
    private void SceneVisibility(object sender, DependencyPropertyChangedEventArgs e) => UpdateEnvironment();
    public void SelectHabitat(Guid id)
    {
        if (!Collection.Habitats.Any(h => h.Id == id)) return;
        Changed?.Invoke();
    }

    public void PrepareDecoratingView() { EndPlay(); _app.Collapse(restoreFocus: false); }

    public void UpdateEnvironment()
    {
        if (_disposed || _app.IsExiting) { _frame.Stop(); StopRendering(); return; }
        bool enabledChanged = Collection.Settings.Enabled != Enabled;
        Collection.Settings.Enabled = Enabled;
        bool wasPaused = Runtime.Suppressed;
        _globalHidden = _app.State.ManuallyHidden;
        Runtime.Suppressed = _app.State.Suppressed || _app.Dictation.Active || _app.Mic.InUse || _draggingFiles;
        Runtime.ReducedMotion = ReducedMotion;
        if (enabledChanged && Enabled) Runtime.Reveal();
        Runtime.ApplySettings();
        if (enabledChanged) Changed?.Invoke();
        if (Runtime.Suppressed && Runtime.PlayMode) Runtime.StopPlay();
        if (wasPaused != Runtime.Suppressed) { _lastTick = _clock.Elapsed; Changed?.Invoke(); }
        var environment = (_globalHidden, Runtime.Suppressed, ReducedMotion);
        if (environment != _lastEnvironment) { _lastEnvironment = environment; Changed?.Invoke(); }
        if (_clock.Elapsed.TotalSeconds - _lastDisplays > 2 || _lastDisplays == 0) Reposition();
        Present();
        bool enabled = Collection.Settings.Enabled && !Runtime.Hidden && !_globalHidden && !_readOnly && Collection.Pets.Count > 0;
        bool visible = _scenes.Keys.Any(s => s.IsVisible) || _visitor?.IsVisible == true || _pinned?.IsVisible == true;
        _lastHasPresentation = visible;
        if (enabled && !Runtime.Suppressed)
        {
            if (visible && !ReducedMotion)
            {
                _frame.Stop();
                if (!_renderHook) { _lastTick = _clock.Elapsed; _renderHook = true; CompositionTarget.Rendering += RenderFrame; }
            }
            else
            {
                StopRendering(); _frame.Interval = TimeSpan.FromSeconds(1);
                if (!_frame.IsEnabled) { _lastTick = _clock.Elapsed; _frame.Start(); }
            }
        }
        else { _frame.Stop(); StopRendering(); }
        if (ReducedMotion || Runtime.Suppressed || !enabled) DrawVisibleScenes();
        ReviewObservation(force: true);
    }

    public void Reposition()
    {
        if (_disposed || _app.IsExiting) return;
        _lastDisplays = _clock.Elapsed.TotalSeconds;
        var display = _app.Displays.Select(_app.Settings.MonitorId);
        if (display is null) { Runtime.ReturnHome(); return; }
        _scale = display.Scale;
        var work = display.WorkArea;
        double workWidth = work.Width / _scale, workHeight = work.Height / _scale;
        double width = Math.Min(Collection.Settings.AllowedWidth, Math.Max(80, workWidth - 32));
        double height = Math.Min(Collection.Settings.AllowedHeight, Math.Max(80, workHeight - 112));
        double islandRight = workWidth / 2 + _app.Settings.HorizontalOffset + _app.Settings.ExpandedWidth / 2 + 16;
        double x = Math.Clamp(islandRight, 0, Math.Max(0, workWidth - width));
        double y = Math.Clamp(_app.Settings.TopOffset + 80, 0, Math.Max(0, workHeight - height));
        _originX = work.Left + x * _scale;
        _originY = work.Top + y * _scale;
        Runtime.SetDesktopRegion(new CompanionRect(24, 24, Math.Max(24, width - 48), Math.Max(24, height - 48)));
        _pinned?.Place(work, _scale, _app.Settings.HorizontalOffset, _app.Settings.TopOffset);
        Present();
    }

    public void SetFileDragging(bool value) { _draggingFiles = value; UpdateEnvironment(); }
    public void ResumeAfterDisplayOrSleep() { _lastTick = _clock.Elapsed; Runtime.Suppressed = true; Reposition(); UpdateEnvironment(); }

    private void RenderFrame(object? sender, EventArgs e)
    { if ((_clock.Elapsed - _lastTick).TotalSeconds >= 1.0 / 31) Tick(sender, e); }
    private void StopRendering()
    { if (_renderHook) { CompositionTarget.Rendering -= RenderFrame; _renderHook = false; } }

    private void Tick(object? sender, EventArgs e)
    {
        if (_disposed || _app.IsExiting) { _frame.Stop(); StopRendering(); return; }
        _reviewFrames++;
        var now = _clock.Elapsed;
        var elapsed = now - _lastTick;
        _lastTick = now;
        if (elapsed.TotalSeconds > 1.5) { ResumeAfterDisplayOrSleep(); return; }
        CompanionPoint? pointer = null;
        bool movingVisible = _visitor?.IsVisible == true || _scenes.Keys.Any(s => s.IsVisible) || _pinned?.IsVisible == true;
        if (movingVisible && !ReducedMotion && Native.GetCursorPos(out var cursor))
        {
            if (Runtime.DesktopVisitorId.HasValue) pointer = new((cursor.X - _originX) / _scale, (cursor.Y - _originY) / _scale);
            else
            {
                var following = Runtime.StateFor(Runtime.FollowingPetId ?? Runtime.PlayingPetId ?? Collection.SelectedPetId ?? Guid.Empty);
                var scene = _scenes.FirstOrDefault(s => s.Key.IsVisible && s.Value == following?.Pet.HabitatId).Key;
                if (scene is not null)
                {
                    var point = scene.PointFromScreen(new Point(cursor.X, cursor.Y));
                    if (point.X >= 0 && point.Y >= 0 && point.X < scene.ActualWidth && point.Y < scene.ActualHeight)
                        pointer = scene.ToHabitatPoint(point);
                }
            }
        }
        if (Runtime.PlayMode && pointer.HasValue) Runtime.SetPlayTarget(pointer.Value);
        double remaining = Math.Min(1, elapsed.TotalSeconds);
        while (remaining > 0.0001) { double step = Math.Min(0.25, remaining); Runtime.Tick(TimeSpan.FromSeconds(step), pointer); remaining -= step; }
        var state = (Runtime.DesktopVisitorId, Runtime.Following, Runtime.PlayMode, Runtime.Hidden);
        if (state != _lastRuntime) { _lastRuntime = state; Changed?.Invoke(); }
        if (now.TotalSeconds - _lastDisplays >= 2) Reposition();
        Present();
        if ((_scenes.Keys.Any(s => s.IsVisible) || _visitor?.IsVisible == true || _pinned?.IsVisible == true) != _lastHasPresentation) UpdateEnvironment();
        DrawVisibleScenes(); Frame?.Invoke();
        ReviewObservation();
    }

    private void DrawScene(CompanionScene scene, Guid id)
    {
        var habitat = Collection.Habitats.FirstOrDefault(h => h.Id == id);
        if (habitat is null) return;
        scene.ReducedMotion = ReducedMotion || Runtime.Suppressed;
        scene.Playing = Runtime.PlayMode && Runtime.SelectedState is { IsDesktop: false } playing && playing.Pet.HabitatId == id && !ReducedMotion && !Runtime.Suppressed;
        scene.PlayTarget = scene.Playing ? Runtime.PlayTarget : null;
        scene.PlayObjectId = Runtime.SelectedState?.Pet.Species switch { PetSpecies.Cat => "yarn", PetSpecies.Turtle => "leaves", PetSpecies.Fish => "bubble-lantern", _ => "ball" };
        scene.SetScene(habitat, Collection.Settings.Enabled && !Runtime.Hidden && !_globalHidden
            ? Runtime.States.Where(s => s.Pet.HabitatId == id && !s.IsDesktop) : Array.Empty<CompanionPetState>(), ElapsedSeconds);
    }
    private void DrawVisibleScenes()
    { foreach (var pair in _scenes.ToArray()) if (pair.Key.IsVisible) DrawScene(pair.Key, pair.Value); }

    private void Present()
    {
        bool show = Collection.Settings.Enabled && !Runtime.Hidden && !_globalHidden && !Runtime.Suppressed;
        var visitorState = Runtime.DesktopVisitorId is { } id ? Runtime.StateFor(id) : null;
        bool beside = show && visitorState is null && Collection.Settings.ShowBesideIsland && !_app.State.Expanded
            && Runtime.SelectedState is { } selected && selected.Pet.HabitatId != Collection.Settings.PinnedHabitatId;
        if (show && (visitorState is not null || beside))
        {
            _visitor ??= new CompanionVisitorWindow(this);
            var state = visitorState ?? Runtime.SelectedState!;
            double x, y;
            if (visitorState is not null) { x = _originX + state.Position.X * _scale; y = _originY + state.Position.Y * _scale; }
            else if (_island is not null && Native.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(_island).Handle, out var island))
            { x = (island.Left + island.Right) / 2.0; y = island.Bottom + 17 * _scale; }
            else { x = _originX; y = _originY; }
            _visitor.Present(state, x, y, _scale, beside);
        }
        else { _visitor?.SetPlayMode(false); _visitor?.Hide(); }
        if (show && Runtime.PlayingPetId is { } playingId && Runtime.StateFor(playingId) is { IsDesktop: true } playingState && Runtime.PlayTarget is { } target)
        {
            _toy ??= new CompanionPlayToyWindow(this);
            _toy.Present(playingState.Pet.Species, _originX + target.X * _scale, _originY + target.Y * _scale, _scale);
        }
        else _toy?.Hide();
        if (show && !_app.State.Expanded && Collection.Settings.PinnedHabitatId is { } pinnedId && Collection.Habitats.Any(h => h.Id == pinnedId))
        {
            if (_pinned is null) { _pinned = new CompanionHabitatWindow(this, pinnedId); Reposition(); }
            _pinned.SetHabitat(pinnedId);
            _pinned.SetPlayMode(Runtime.PlayMode && Runtime.SelectedState is { IsDesktop: false } playing && playing.Pet.HabitatId == pinnedId);
            if (!_pinned.IsVisible) _pinned.Show();
        }
        else { _pinned?.SetPlayMode(false); _pinned?.Hide(); }
    }

    private void OnPersistentChange()
    {
        if (Collection.Moments.Count > _momentCount) { _momentCount = Collection.Moments.Count; Sound("discovery"); }
        if (!_readOnly) { _dirty = true; _save.Stop(); _save.Start(); }
        Changed?.Invoke();
    }
    private void Mutation(Action action, string? status = null)
    {
        if (_disposed || _app.IsExiting || _readOnly || !Enabled) { Changed?.Invoke(); return; }
        try { action(); if (status is not null) _status = status; }
        catch (ArgumentException e) { _status = e.Message; }
        catch (InvalidOperationException e) { _status = e.Message; }
        Runtime.ApplySettings(); OnPersistentChange(); UpdateEnvironment(); DrawVisibleScenes();
    }
    public void Adopt(string speciesId, string name, string colorId, Guid habitatId)
    {
        if (!Enum.TryParse<PetSpecies>(speciesId, true, out var species) || species == PetSpecies.Unknown) return;
        Mutation(() => { Runtime.Reveal(); Runtime.Adopt(species, name, colorId, habitatId); }, "Welcome home. Select a companion to visit, play, or feed.");
        Sound("greeting");
    }
    public void SelectPet(Guid id) => Mutation(() => { Runtime.StopPlay(); Runtime.Select(id); });
    public void RenamePet(Guid id, string name) => Mutation(() => { if (!Runtime.Rename(id, name)) _status = "Enter a name of 1 to 32 characters."; });
    public bool AssignHabitat(Guid id, Guid habitatId)
    { bool result = false; Mutation(() => { result = Runtime.AssignHabitat(id, habitatId); _status = result ? "Moved home with their favorites and Moments." : "This companion needs a compatible land or water habitat."; }); return result; }
    public void SetShowBesideIsland(bool value) => Mutation(() => Collection.Settings.ShowBesideIsland = value);
    public void SetFollowing(bool value) => Mutation(() => { if (value) Runtime.Reveal(); if (Collection.SelectedPetId is { } id && !Runtime.SetFollow(id, value)) _status = "Following pauses with Reduce motion or utility suppression."; else _status = value ? "Following slowly. Passive pets remain click-through. Return home ends following." : "Following is off."; });
    public void Visit() => Mutation(() => { Runtime.Reveal(); if (Collection.SelectedPetId is { } id && Runtime.Visit(id)) _status = "Visiting the allowed area beside the island."; else _status = "Choose a cat, dog, or turtle. Fish stay in their water habitat; Reduce motion keeps pets home."; });
    public void ReturnHome() => Mutation(() => { Runtime.StopPlay(); Runtime.ReturnHome(); }, "Returning home. Following and Play are off.");
    public void HideForNow() => Mutation(Runtime.HideForNow, "Companions are hidden for this session. Use Show companions or the tray to bring them back.");
    public void Reveal() => Mutation(Runtime.Reveal, "Welcome back.");
    public void StartPlay() => Mutation(() => { Runtime.Reveal(); if (Collection.SelectedPetId is { } id && Runtime.StartPlay(id)) _status = "Play lasts 30 seconds. Click to pet, drag the visitor, or guide the activity. Escape or Exit play ends it."; else _status = "Play movement is unavailable with Reduce motion or while recording."; });
    public void EndPlay() => Mutation(Runtime.StopPlay, "Play ended. Desktop pets are click-through again.");
    public void GuidePlayTarget(double x, double y)
    { if (Runtime.PlayMode) Runtime.SetPlayTarget(new CompanionPoint(x, y)); }
    public void Feed() { Mutation(() => { if (Collection.SelectedPetId is { } id) Runtime.Feed(id); }, "A little snack, just for pleasure."); Sound("greeting"); }
    public void Pet() { Mutation(() => { if (Collection.SelectedPetId is { } id) Runtime.Pet(id); }, "A quiet moment together."); Sound("greeting"); }
    public void SetActivity(string value) => Mutation(() => Collection.Settings.Activity = value);
    public void SetSize(string value) => Mutation(() => Collection.Settings.Size = value);
    public void SetAutoVisits(bool value) => Mutation(() => Collection.Settings.AutoVisits = value);
    public void SetSounds(bool value) => Mutation(() => Collection.Settings.Sounds = value);
    public void SetAllowedArea(double width, double height) => Mutation(() => { Collection.Settings.AllowedWidth = width; Collection.Settings.AllowedHeight = height; Reposition(); });
    public void PinHabitat(Guid id) => Mutation(() => { Collection.Settings.PinnedHabitatId = id; var old = _pinned; _pinned = null; old?.CloseManaged(); }, "Pinned habitat. It is passive and click-through; use Decorate to edit it.");
    public void SetPinned(bool value) => Mutation(() => { if (!value) Collection.Settings.PinnedHabitatId = null; else Collection.Settings.PinnedHabitatId ??= Collection.Habitats.First().Id; });
    public bool PlaceDecoration(Guid habitatId, string contentId, double x, double y)
    { bool placed = false; Mutation(() => { placed = Runtime.PlaceDecoration(habitatId, contentId, new(x, y), out var error); _status = placed ? "Decoration placed. Pets can discover it in their routines." : error; }); return placed; }
    public bool MoveDecoration(Guid habitatId, Guid decorationId, double x, double y)
    { bool moved = false; Mutation(() => { moved = Runtime.MoveDecoration(habitatId, decorationId, new(x, y), out var error); _status = moved ? "Decoration moved." : error; }); return moved; }
    public void RemoveDecoration(Guid habitatId, Guid decorationId) => Mutation(() => Runtime.RemoveDecoration(habitatId, decorationId), "Decoration returned to your collection.");
    public void DragVisitor(double physicalX, double physicalY)
    {
        if (!Runtime.PlayMode || Runtime.DesktopVisitorId is not { } id || Runtime.StateFor(id) is not { } state) return;
        var point = new CompanionPoint((physicalX - _originX) / _scale, (physicalY - _originY) / _scale);
        Runtime.MovePlayingPet(id, point);
        Present();
    }

    private void Sound(string id)
    {
        if (!Enabled || !Collection.Settings.Sounds || Runtime.Suppressed || _app.Dictation.Active || _app.Mic.InUse || ElapsedSeconds - _lastSound < 5) return;
        _lastSound = ElapsedSeconds;
        try
        {
            var resource = Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/Companions/Sounds/{id}.wav"));
            if (resource is not null) using (var player = new SoundPlayer(resource.Stream)) player.Play();
        }
        catch (Exception e) { AppLog.Write("Companions.Sound", e); }
    }
    private void QueueSave()
    {
        if (!_dirty || _readOnly) return;
        _dirty = false;
        var snapshot = JsonSerializer.Deserialize<CompanionCollection>(JsonSerializer.Serialize(Collection))!;
        _writes = WriteAfter(_writes, snapshot);
    }
    private async Task WriteAfter(Task previous, CompanionCollection snapshot)
    {
        try
        {
            await previous.ConfigureAwait(false);
            bool saved = await Task.Run(() => _store.Save(snapshot)).ConfigureAwait(false);
            if (!saved && !_disposed) await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                Runtime.HideForNow(); _readOnly = true; _status = "The companion save changed to an unsupported or damaged record. It is preserved; editing is disabled.";
                _frame.Stop(); StopRendering(); UpdateEnvironment(); Changed?.Invoke();
            });
        }
        catch (Exception e)
        {
            AppLog.Write("Companions.Save", e);
            if (!_disposed) await Application.Current.Dispatcher.InvokeAsync(() => { _dirty = true; _status = "Companion changes could not be saved. Your previous save and backup are preserved."; Changed?.Invoke(); });
        }
    }
    public async Task FlushAsync()
    {
        _frame.Stop(); StopRendering(); _save.Stop(); QueueSave();
        try { await _writes.WaitAsync(TimeSpan.FromSeconds(8)); }
        catch (TimeoutException e) { AppLog.Write("Companions.FinalSaveTimeout", e); }
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _frame.Stop(); StopRendering(); _save.Stop();
        Runtime.Changed -= OnPersistentChange;
        SystemParameters.StaticPropertyChanged -= SystemSettingsChanged;
        foreach (var scene in _scenes.Keys) scene.IsVisibleChanged -= SceneVisibility;
        _scenes.Clear(); _visitor?.CloseManaged(); _toy?.CloseManaged(); _pinned?.CloseManaged();
        Frame = null; Changed = null; _clock.Stop();
    }

    private void ReviewObservation(bool force = false)
    {
        if (Environment.GetEnvironmentVariable("KORA_ISLAND_REVIEW_DIAGNOSTICS") != "1") return;
        if (!force && ElapsedSeconds - _lastReview < 0.5) return;
        _lastReview = ElapsedSeconds;
        try
        {
            Native.GetCursorPos(out var cursor);
            Native.Rect rectangle = default;
            if (_visitor?.IsVisible == true) Native.GetWindowRect(_visitor.NativeHandle, out rectangle);
            var visitor = Runtime.StateFor(Runtime.DesktopVisitorId ?? Guid.Empty);
            File.WriteAllText(Path.Combine(AppLog.DataDirectory, "review-observation.json"), JsonSerializer.Serialize(new
            {
                Time = ElapsedSeconds, Frames = _reviewFrames, Scale = _scale, TimerRunning = _frame.IsEnabled || _renderHook,
                Runtime.Following, Runtime.PlayMode, Runtime.DesktopVisitorId, Runtime.Suppressed, ReducedMotion,
                VisitorVisible = _visitor?.IsVisible == true, VisitorHandle = _visitor?.NativeHandle.ToInt64(),
                VisitorStyle = _visitor is null ? 0 : Native.GetWindowLongPtr(_visitor.NativeHandle, Native.GwlExStyle).ToInt64(),
                VisitorRect = new { rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom },
                Position = visitor?.Position, Velocity = visitor?.Velocity, Activity = visitor?.Activity.ToString(),
                Cursor = new { cursor.X, cursor.Y }, Foreground = Native.GetForegroundWindow().ToInt64(),
                CaptureExcluded = _visitor?.CaptureExcluded, PinnedVisible = _pinned?.IsVisible == true,
                Pets = Runtime.States.Select(s => new { s.Pet.Id, s.Pet.SpeciesId, s.Position, Activity = s.Activity.ToString(), s.Routine }).ToArray()
            }));
        }
        catch (IOException) { }
    }
}
