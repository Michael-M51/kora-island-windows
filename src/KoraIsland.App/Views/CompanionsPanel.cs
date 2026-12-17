using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

public sealed class CompanionsPanel : UserControl, IDisposable
{
    private CompanionService? _service;
    private readonly StackPanel _body = new();
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Dictionary<string, double> _scrollPositions = new();
    private readonly Dictionary<string, FrameworkElement> _pages = new();
    private readonly Dictionary<string, ToggleButton> _tabs = new();
    private readonly TextBlock _status = CompanionUi.Note("");
    private readonly ComboBox _habitats = CompanionUi.Choice("Choose a habitat");
    private readonly ComboBox _pets = CompanionUi.Choice("Selected companion");
    private readonly CompanionScene _scene = new() { Width = 320, Height = 160, MinHeight = 160, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _petDetails = CompanionUi.Note("");
    private readonly TextBlock _mood = CompanionUi.Note("");
    private readonly TextBox _rename = CompanionUi.Field("Companion name", 30);
    private readonly ComboBox _assignment = CompanionUi.Choice("Companion's home");
    private readonly CheckBox _follow = CompanionUi.Toggle("Follow mouse", "Walk gently behind the pointer until you turn this off or return home.");
    private readonly Button _visit;
    private readonly Button _return;
    private readonly Button _hide;
    private readonly Button _play;
    private readonly Button _feed;
    private readonly Button _hello;
    private readonly Button _assign;
    private readonly Expander _manage;
    private readonly CheckBox _beside = CompanionUi.Toggle("Show beside the island", "Show the selected pet below the collapsed island.");
    private readonly CheckBox _automatic = CompanionUi.Toggle("Automatic desktop visits", "Occasional short visits, with at least ten minutes between them. Desktop roaming starts off.");
    private readonly CheckBox _sounds = CompanionUi.Toggle("Companion sounds", "Soft original sounds. Always quiet during recording.");
    private readonly ComboBox _activity = CompanionUi.Choice("Companion activity");
    private readonly ComboBox _size = CompanionUi.Choice("Companion size");
    private readonly TextBox _areaWidth = CompanionUi.Field("Allowed desktop area width", 4);
    private readonly TextBox _areaHeight = CompanionUi.Field("Allowed desktop area height", 4);
    private readonly TextBlock _motionNote = CompanionUi.Note("");
    private readonly TextBlock _visitNote = CompanionUi.Note("");
    private readonly StackPanel _adoption = new();
    private readonly StackPanel _moments = new();
    private readonly CheckBox _pin = CompanionUi.Toggle("Pin this habitat to the desktop", "A compact home window with the same pets and decorations.");
    private CompanionHabitatEditor? _editor;
    private Window? _decorator;
    private Guid _habitatId;
    private string _page = "Home";
    private bool _refreshing;
    private bool _disposed;
    private string? _momentsStamp;
    private Guid? _moodPetId;
    private string? _lastMood;
    private double _lastMoodAt = double.NegativeInfinity;

    public CompanionsPanel()
    {
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        SetResourceReference(ForegroundProperty, "Text");
        AutomationProperties.SetName(this, "Companions");
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var title in new[] { "Home", "Adopt", "Decorate", "Moments", "Options" })
        {
            var button = new ToggleButton { Content = title, Padding = new Thickness(9, 6, 9, 6), Margin = new Thickness(0, 0, 3, 3) };
            AutomationProperties.SetName(button, "Companions " + title.ToLowerInvariant());
            button.Click += (_, _) => ShowPage(title);
            tabs.Children.Add(button);
            _tabs.Add(title, button);
        }
        root.Children.Add(tabs);
        _scroll.Content = _body;
        Grid.SetRow(_scroll, 1); root.Children.Add(_scroll);
        _status.Margin = new Thickness(0, 7, 6, 0);
        _status.FontSize = 10;
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        Grid.SetRow(_status, 2); root.Children.Add(_status);
        Content = root;

        var home = new StackPanel { Margin = new Thickness(0, 0, 7, 0) };
        home.Children.Add(CompanionUi.Label("A little home"));
        home.Children.Add(_habitats);
        _scene.Margin = new Thickness(0, 7, 0, 5);
        home.Children.Add(CompanionUi.SceneBorder(_scene));
        home.Children.Add(_pets);
        _petDetails.Margin = new Thickness(0, 7, 0, 7);
        home.Children.Add(_petDetails);
        _mood.Margin = new Thickness(0, 0, 0, 6);
        _mood.Visibility = Visibility.Collapsed;
        _mood.ToolTip = "A description of their current routine. There is nothing you need to maintain.";
        home.Children.Add(_mood);
        var actions = new WrapPanel();
        actions.Children.Add(_visit = CompanionUi.Button("Visit", () => _service?.Visit(), "Invite the selected land companion onto the desktop."));
        actions.Children.Add(_return = CompanionUi.Button("Return home", () => _service?.ReturnHome(), "End following and return the visitor to its habitat."));
        actions.Children.Add(_hide = CompanionUi.Button("Hide for now", () => _service?.HideForNow(), "Hide all companion presentations until you open Companions or invite a pet again."));
        actions.Children.Add(_play = CompanionUi.Button("Play for 30 sec", () => { if (_service?.Playing == true) _service.EndPlay(); else _service?.StartPlay(); }, "Enter a brief play session. Only Play mode accepts clicks on a desktop pet. Escape exits."));
        actions.Children.Add(_feed = CompanionUi.Button("Feed", () => _service?.Feed(), "A pleasant snack animation. Pets never need feeding to stay well."));
        actions.Children.Add(_hello = CompanionUi.Button("Say hello", () => _service?.Pet(), "Give the selected companion a little attention."));
        home.Children.Add(actions);
        home.Children.Add(_follow);
        home.Children.Add(_visitNote);
        _motionNote.Margin = new Thickness(0, 5, 0, 6);
        home.Children.Add(_motionNote);
        _manage = new Expander { Header = "Name and home", Margin = new Thickness(0, 7, 0, 0) };
        var fields = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        fields.Children.Add(_rename);
        fields.Children.Add(CompanionUi.Button("Rename", Rename, "Save this companion's name."));
        fields.Children.Add(CompanionUi.Label("Habitat")); fields.Children.Add(_assignment);
        fields.Children.Add(_assign = CompanionUi.Button("Move to this home", Assign, "Move the selected companion into a compatible habitat."));
        _manage.Content = fields; home.Children.Add(_manage);
        _pages.Add("Home", home);

        var adopt = new StackPanel { Margin = new Thickness(0, 0, 7, 0) };
        adopt.Children.Add(CompanionUi.Label("Meet your companions"));
        adopt.Children.Add(CompanionUi.Note("Every species is available now. Choose a coat, name your pet, and give it a home."));
        adopt.Children.Add(_adoption);
        _pages.Add("Adopt", adopt);

        var decorate = new StackPanel { Margin = new Thickness(0, 0, 7, 0) };
        decorate.Children.Add(CompanionUi.Label("Make it their home"));
        decorate.Children.Add(CompanionUi.Button("Open larger decorating view", OpenDecorator, "Open the same saved habitat with more room to place objects."));
        decorate.Children.Add(_pin);
        _pages.Add("Decorate", decorate);

        var moments = new StackPanel { Margin = new Thickness(0, 0, 7, 0) };
        moments.Children.Add(CompanionUi.Label("Moments"));
        moments.Children.Add(CompanionUi.Note("Little discoveries from your pets' own routines. Each is recorded once and can add a decoration to your collection."));
        moments.Children.Add(_moments);
        _pages.Add("Moments", moments);
        _pages.Add("Options", BuildOptions());

        _habitats.SelectionChanged += (_, _) =>
        {
            if (_refreshing || _habitats.SelectedValue is not Guid id) return;
            _habitatId = id;
            _service?.SelectHabitat(id);
            AttachScene();
            _editor?.SetHabitat(id);
            Refresh();
        };
        _pets.SelectionChanged += (_, _) =>
        {
            if (!_refreshing && _pets.SelectedValue is Guid id && _service is not null)
            {
                var pet = _service.Collection.Pets.FirstOrDefault(x => x.Id == id);
                if (pet is not null) _habitatId = pet.HabitatId;
                _service.SelectPet(id);
            }
        };
        _follow.Checked += (_, _) => { if (!_refreshing) _service?.SetFollowing(true); };
        _follow.Unchecked += (_, _) => { if (!_refreshing) _service?.SetFollowing(false); };
        _assignment.SelectionChanged += (_, _) =>
        {
            if (!_refreshing) _assign.IsEnabled = _assignment.SelectedValue is Guid && _service?.Runtime.SelectedState is not null;
        };
        _pin.Checked += (_, _) => { if (!_refreshing && _habitatId != Guid.Empty) _service?.PinHabitat(_habitatId); };
        _pin.Unchecked += (_, _) => { if (!_refreshing) _service?.SetPinned(false); };
        _scene.SceneClick += (x, y) =>
        {
            if (_service?.Playing == true && _service.Runtime.SelectedState?.IsDesktop == false)
                _service.GuidePlayTarget(x, y);
        };
        Loaded += (_, _) => { Refresh(); AttachScene(); };
        Unloaded += (_, _) => _service?.DetachScene(_scene);
        ShowPage("Home");
    }

    internal void Attach(CompanionService service)
    {
        if (_service is not null) { _service.Changed -= Refresh; _service.Frame -= UpdateMood; }
        _service = service;
        service.Changed += Refresh;
        service.Frame += UpdateMood;
        _editor = new CompanionHabitatEditor(service, compact: true);
        ((StackPanel)_pages["Decorate"]).Children.Add(_editor);
        BuildAdoption();
        Refresh();
        AttachScene();
    }

    private void ShowPage(string title)
    {
        if (title != "Home" && _service?.Playing == true) _service.EndPlay();
        _scrollPositions[_page] = _scroll.VerticalOffset;
        _page = title;
        foreach (var pair in _tabs) pair.Value.IsChecked = pair.Key == title;
        _body.Children.Clear();
        _body.Children.Add(_pages[title]);
        if (title == "Home") AttachScene(); else _service?.DetachScene(_scene);
        if (title == "Home") UpdateMood();
        if (title == "Decorate") _editor?.SetHabitat(_habitatId);
        double offset = _scrollPositions.TryGetValue(title, out var saved) ? saved : 0;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!_disposed && _page == title) _scroll.ScrollToVerticalOffset(offset);
        }));
    }

    private StackPanel BuildOptions()
    {
        var options = new StackPanel { Margin = new Thickness(0, 0, 7, 0) };
        options.Children.Add(CompanionUi.Label("At your pace"));
        options.Children.Add(CompanionUi.Note("Manage Companions in Settings → Modules → Module options."));
        options.Children.Add(_beside);
        options.Children.Add(CompanionUi.Label("Activity"));
        _activity.DisplayMemberPath = ""; _activity.SelectedValuePath = "";
        _activity.ItemsSource = new[] { "Quiet", "Balanced", "Playful" };
        options.Children.Add(_activity);
        options.Children.Add(CompanionUi.Note("Quiet rests more and skips spontaneous desktop visits. Follow mouse remains an explicit choice."));
        options.Children.Add(CompanionUi.Label("Size"));
        _size.DisplayMemberPath = ""; _size.SelectedValuePath = "";
        _size.ItemsSource = new[] { "Small", "Medium", "Large" };
        options.Children.Add(_size);
        options.Children.Add(_automatic);
        options.Children.Add(_sounds);
        options.Children.Add(CompanionUi.Label("Allowed desktop area"));
        options.Children.Add(CompanionUi.Note("A small area below the island, kept inside its monitor's work area. Width and height are in logical pixels."));
        var area = new Grid { Margin = new Thickness(0, 6, 0, 4) };
        area.ColumnDefinitions.Add(new ColumnDefinition()); area.ColumnDefinitions.Add(new ColumnDefinition());
        _areaWidth.Margin = new Thickness(0, 0, 5, 0); _areaHeight.Margin = new Thickness(5, 0, 0, 0);
        var width = new StackPanel(); width.Children.Add(CompanionUi.Note("Width")); width.Children.Add(_areaWidth);
        var height = new StackPanel(); height.Children.Add(CompanionUi.Note("Height")); height.Children.Add(_areaHeight);
        Grid.SetColumn(height, 1); area.Children.Add(width); area.Children.Add(height); options.Children.Add(area);
        options.Children.Add(CompanionUi.Button("Apply allowed area", ApplyArea, "Set an allowed area from 160 to 900 pixels wide and 100 to 600 pixels tall."));
        options.Children.Add(CompanionUi.Note("Reduced motion in Kora Settings keeps pets resting and removes desktop motion. Your collection stays safe when Companions is off."));
        options.Children.Add(CompanionUi.Button("Show companions again", () => _service?.Reveal(), "Bring hidden companions back into view."));
        _beside.Checked += (_, _) => { if (!_refreshing) _service?.SetShowBesideIsland(true); };
        _beside.Unchecked += (_, _) => { if (!_refreshing) _service?.SetShowBesideIsland(false); };
        _automatic.Checked += (_, _) => { if (!_refreshing) _service?.SetAutoVisits(true); };
        _automatic.Unchecked += (_, _) => { if (!_refreshing) _service?.SetAutoVisits(false); };
        _sounds.Checked += (_, _) => { if (!_refreshing) _service?.SetSounds(true); };
        _sounds.Unchecked += (_, _) => { if (!_refreshing) _service?.SetSounds(false); };
        _activity.SelectionChanged += (_, _) => { if (!_refreshing && _activity.SelectedItem is string value) _service?.SetActivity(value); };
        _size.SelectionChanged += (_, _) => { if (!_refreshing && _size.SelectedItem is string value) _service?.SetSize(value); };
        return options;
    }

    private void BuildAdoption()
    {
        if (_service is null) return;
        _adoption.Children.Clear();
        foreach (var species in CompanionCatalog.Species)
        {
            var stack = new StackPanel();
            var heading = new DockPanel();
            var portrait = CompanionUi.Image(CompanionArt.GetPetFrame(species.Id, species.Colors[0], "idle", 0), 48);
            portrait.Margin = new Thickness(0, 0, 9, 0); DockPanel.SetDock(portrait, Dock.Left); heading.Children.Add(portrait);
            var label = new TextBlock { Text = species.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            heading.Children.Add(label); stack.Children.Add(heading);
            var color = CompanionUi.Choice(species.Name + " color");
            color.ItemsSource = species.Colors.Select(x => new CompanionChoice(x, CompanionUi.Title(x))).ToArray();
            color.SelectedIndex = 0;
            color.SelectionChanged += (_, _) => { if (color.SelectedValue is string value) portrait.Source = CompanionArt.GetPetFrame(species.Id, value, "idle", 0); };
            var name = CompanionUi.Field("Name for your " + species.Name.ToLowerInvariant(), 30);
            name.Text = species.Name switch { "Cat" => "Miso", "Dog" => "Biscuit", "Turtle" => "Clover", _ => "Bubbles" };
            name.Margin = new Thickness(0, 5, 0, 5);
            var home = CompanionUi.Choice(species.Name + " adoption habitat");
            home.ItemsSource = _service.Collection.Habitats.Where(x => CompanionCatalog.Compatible(species.Species, x.Kind)).Select(x => new CompanionChoice(x.Id, x.Name)).ToArray();
            var defaultKind = species.Species switch { PetSpecies.Dog => HabitatKind.Garden, PetSpecies.Turtle => HabitatKind.PondGarden, PetSpecies.Fish => HabitatKind.Aquarium, _ => HabitatKind.CozyNook };
            home.SelectedValue = _service.Collection.Habitats.FirstOrDefault(x => x.Kind == defaultKind)?.Id;
            if (home.SelectedIndex < 0) home.SelectedIndex = 0;
            stack.Children.Add(color); stack.Children.Add(name); stack.Children.Add(home);
            stack.Children.Add(CompanionUi.Button("Adopt " + species.Name.ToLowerInvariant(), () =>
            {
                if (_service is null || home.SelectedValue is not Guid habitatId || color.SelectedValue is not string colorId) return;
                if (string.IsNullOrWhiteSpace(name.Text)) { _status.Text = "Give your companion a name first."; name.Focus(); return; }
                _service.Adopt(species.Id, name.Text.Trim(), colorId, habitatId);
                _habitatId = habitatId;
                Refresh();
                _scrollPositions["Home"] = 0;
                ShowPage("Home");
            }, "Adopt a " + species.Name.ToLowerInvariant() + " with this name, color and habitat.", accent: true));
            _adoption.Children.Add(CompanionUi.Card(stack));
        }
    }

    private void Rename()
    {
        if (_service?.Collection.SelectedPetId is not Guid id) return;
        if (string.IsNullOrWhiteSpace(_rename.Text)) { _status.Text = "A name cannot be empty."; _rename.Focus(); return; }
        _service.RenamePet(id, _rename.Text.Trim());
    }

    private void Assign()
    {
        if (_service?.Collection.SelectedPetId is Guid id && _assignment.SelectedValue is Guid habitatId)
        {
            if (_service.AssignHabitat(id, habitatId)) { _habitatId = habitatId; Refresh(); }
        }
    }

    private void ApplyArea()
    {
        if (!double.TryParse(_areaWidth.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var width) ||
            !double.TryParse(_areaHeight.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var height) ||
            !double.IsFinite(width) || !double.IsFinite(height) || width < 160 || width > 900 || height < 100 || height > 600)
        { _status.Text = "Use a width from 160 to 900 and a height from 100 to 600."; return; }
        _service?.SetAllowedArea(width, height);
    }

    private void AttachScene()
    {
        if (_service is not null && IsLoaded && _page == "Home" && _habitatId != Guid.Empty) _service.AttachScene(_scene, _habitatId);
    }

    private void Refresh()
    {
        if (_disposed || _service is null) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(Refresh)); return; }
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            if (!_service.Enabled) CloseDecorator();
            var collection = _service.Collection;
            var settings = collection.Settings;
            if (!collection.Habitats.Any(x => x.Id == _habitatId))
                _habitatId = collection.Pets.FirstOrDefault(x => x.Id == collection.SelectedPetId)?.HabitatId ?? collection.Habitats.FirstOrDefault()?.Id ?? Guid.Empty;
            _habitats.ItemsSource = collection.Habitats.Select(x => new CompanionChoice(x.Id, x.Name)).ToArray();
            _habitats.SelectedValue = _habitatId;
            _pets.ItemsSource = collection.Pets.Select(x => new CompanionChoice(x.Id, x.Name + " · " + (CompanionCatalog.SpeciesFor(x.Species)?.Name ?? CompanionUi.Title(x.SpeciesId)))).ToArray();
            _pets.SelectedValue = collection.SelectedPetId;
            var pet = collection.Pets.FirstOrDefault(x => x.Id == collection.SelectedPetId);
            if (_moodPetId != collection.SelectedPetId)
            {
                _moodPetId = collection.SelectedPetId;
                _lastMood = null;
                _lastMoodAt = double.NegativeInfinity;
            }
            UpdateMood();
            _petDetails.Text = pet is null ? "Adopt a companion to begin. Every species has a home ready." : pet.Name + " · " + CompanionUi.Title(pet.ColorId) + " · Bond " + Math.Floor(pet.Bond).ToString(CultureInfo.CurrentCulture) + (pet.Favorites.Count > 0 ? "\nFavorites: " + string.Join(", ", pet.Favorites.Select(x => CompanionCatalog.DecorationFor(x)?.Name ?? CompanionUi.Title(x))) : "\nBond grows through pleasant little interactions. It never falls while you're away.");
            if (!_rename.IsKeyboardFocusWithin) _rename.Text = pet?.Name ?? "";
            _assignment.ItemsSource = collection.Habitats.Where(x => pet is null || CompanionCatalog.Compatible(pet.Species, x.Kind)).Select(x => new CompanionChoice(x.Id, x.Name)).ToArray();
            _assignment.SelectedValue = pet?.HabitatId;
            _assign.IsEnabled = pet is not null && pet.Species != PetSpecies.Unknown && _assignment.SelectedValue is Guid;
            _visit.IsEnabled = pet is not null && pet.Species is not (PetSpecies.Fish or PetSpecies.Unknown) && settings.Enabled && !_service.ReducedMotion && !_service.Suppressed;
            _return.IsEnabled = _service.Runtime.DesktopVisitorId.HasValue || _service.Runtime.Following || _service.Playing;
            _hide.IsEnabled = collection.Pets.Count > 0 && settings.Enabled && !_service.Hidden;
            _play.IsEnabled = pet is not null && pet.Species != PetSpecies.Unknown && settings.Enabled && !_service.ReducedMotion && !_service.Suppressed;
            _play.Content = _service.Playing ? "End play" : (pet is null ? "Play for 30 sec" : (CompanionCatalog.SpeciesFor(pet.Species)?.PlayName ?? "Play") + " · 30 sec");
            _feed.IsEnabled = pet is not null && pet.Species != PetSpecies.Unknown && settings.Enabled && !_service.Hidden && !_service.Suppressed;
            _hello.IsEnabled = pet is not null && pet.Species != PetSpecies.Unknown && settings.Enabled && !_service.Hidden && !_service.Suppressed;
            _manage.IsEnabled = pet is not null;
            _follow.IsChecked = _service.Following;
            _follow.IsEnabled = pet is not null && pet.Species != PetSpecies.Unknown && settings.Enabled && !_service.ReducedMotion && !_service.Suppressed;
            _visitNote.Text = pet?.SpeciesId == "fish" ? "Fish follow the pointer and play inside their water habitat." : "Desktop pets let clicks pass through. Enter Play before petting or dragging them.";
            if (_service.Runtime.DesktopVisitorId is Guid visitorId && visitorId != pet?.Id)
            {
                var visitor = collection.Pets.FirstOrDefault(x => x.Id == visitorId);
                if (visitor is not null) _visitNote.Text = visitor.Name + " is visiting the desktop. Return home sends them back.\n" + _visitNote.Text;
            }
            _motionNote.Text = _service.ReducedMotion ? "Reduced motion is on. Pets rest at home; visits, play movement and following are paused. Change this in Kora Settings → Appearance → Advanced appearance." : _service.Suppressed ? "Kora's current activity has priority. Companion motion is paused until the utility is ready again." : "";
            _beside.IsChecked = settings.ShowBesideIsland;
            _automatic.IsChecked = settings.AutoVisits; _automatic.IsEnabled = !_service.ReducedMotion;
            _sounds.IsChecked = settings.Sounds; _activity.SelectedItem = settings.Activity; _size.SelectedItem = settings.Size;
            if (!_areaWidth.IsKeyboardFocusWithin) _areaWidth.Text = settings.AllowedWidth.ToString("0", CultureInfo.CurrentCulture);
            if (!_areaHeight.IsKeyboardFocusWithin) _areaHeight.Text = settings.AllowedHeight.ToString("0", CultureInfo.CurrentCulture);
            _pin.IsChecked = settings.PinnedHabitatId == _habitatId;
            foreach (var page in _pages.Where(x => x.Key != "Moments")) page.Value.IsEnabled = !_service.ReadOnly;
            _status.Text = _service.Status;
            UpdateMoments();
            _editor?.SetHabitat(_habitatId);
            AttachScene();
        }
        finally { _refreshing = false; }
    }

    private void UpdateMoments()
    {
        if (_service is null) return;
        string stamp = string.Join("|", _service.Collection.Moments.Select(x => x.Id + ":" + x.PetId));
        if (_momentsStamp == stamp) return;
        _momentsStamp = stamp;
        _moments.Children.Clear();
        if (_service.Collection.Moments.Count == 0)
        {
            _moments.Children.Add(CompanionUi.Card(CompanionUi.Note("Your first moment will appear when a pet discovers something at home. Try a box for a cat, a ball for a dog, a basking rock for a turtle, or an arch for a fish.")));
            return;
        }
        foreach (var moment in _service.Collection.Moments.OrderByDescending(x => x.At))
        {
            var row = new DockPanel();
            var art = CompanionUi.Image(CompanionArt.MomentIcon(moment.SpeciesId, moment.IllustrationId), 48);
            art.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(art, Dock.Left); row.Children.Add(art);
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = moment.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            content.Children.Add(CompanionUi.Note(moment.PetName + " · " + moment.At.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)));
            content.Children.Add(CompanionUi.Note(moment.Description));
            if (!string.IsNullOrEmpty(moment.UnlockId))
            {
                var decoration = CompanionCatalog.Decorations.FirstOrDefault(x => x.UnlockId == moment.UnlockId);
                content.Children.Add(CompanionUi.Note("Decoration unlocked: " + (decoration?.Name ?? CompanionUi.Title(moment.UnlockId))));
            }
            row.Children.Add(content);
            _moments.Children.Add(CompanionUi.Card(row));
        }
    }

    private void UpdateMood()
    {
        if (_disposed || _service is null || !IsVisible || _page != "Home") return;
        double now = _service.ElapsedSeconds;
        if (now - _lastMoodAt < 1) return;
        _lastMoodAt = now;
        string mood = _service.Runtime.SelectedState?.Mood ?? "";
        if (_lastMood == mood) return;
        _lastMood = mood;
        _mood.Text = string.IsNullOrEmpty(mood) ? "" : "Mood · " + mood;
        _mood.Visibility = string.IsNullOrEmpty(mood) ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(_mood, string.IsNullOrEmpty(mood) ? "" : "Companion mood: " + mood);
    }

    private void OpenDecorator()
    {
        if (_service is null || !_service.Enabled) return;
        _service.PrepareDecoratingView();
        if (_decorator is not null) { _decorator.Activate(); return; }
        var editor = new CompanionHabitatEditor(_service, compact: false);
        editor.SetHabitat(_habitatId);
        var body = new StackPanel { Margin = new Thickness(20) };
        body.Children.Add(new TextBlock { Text = "Make a little home", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
        body.Children.Add(editor);
        var window = new Window { Title = "Kora Companions · Decorate", Width = 730, Height = 680, MinWidth = 650, MinHeight = 540, Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, WindowStartupLocation = WindowStartupLocation.CenterScreen, UseLayoutRounding = true, SnapsToDevicePixels = true };
        window.SetResourceReference(Window.BackgroundProperty, "IslandBackground");
        window.SetResourceReference(Window.ForegroundProperty, "Text");
        AutomationProperties.SetName(window, "Kora Companions decorating view");
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_decorator, window)) _decorator = null;
            editor.Dispose();
        };
        _decorator = window;
        window.Show();
        window.Activate();
    }

    private void CloseDecorator()
    {
        var window = _decorator;
        _decorator = null;
        window?.Close();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_service is not null) { _service.Changed -= Refresh; _service.Frame -= UpdateMood; _service.DetachScene(_scene); }
        _editor?.Dispose();
        CloseDecorator();
    }
}

internal sealed record CompanionChoice(object Id, string Label)
{
    public override string ToString() => Label;
}

internal static class CompanionUi
{
    public static TextBlock Label(string text) { var label = new TextBlock { Text = text, Margin = new Thickness(0, 9, 0, 6) }; label.SetResourceReference(FrameworkElement.StyleProperty, "SectionLabel"); return label; }
    public static TextBlock Note(string text) { var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 5) }; note.SetResourceReference(FrameworkElement.StyleProperty, "MutedText"); return note; }
    public static string Title(string value) => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(value.Replace('-', ' '));
    public static Button Button(string text, Action clicked, string help, bool accent = false)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 4, 5, 4), ToolTip = help, Padding = new Thickness(10, 7, 10, 7) };
        if (accent) button.SetResourceReference(FrameworkElement.StyleProperty, "AccentButton");
        AutomationProperties.SetName(button, text); AutomationProperties.SetHelpText(button, help);
        button.Click += (_, _) => clicked(); return button;
    }
    public static CheckBox Toggle(string text, string help) { var box = new CheckBox { Content = text, ToolTip = help, Margin = new Thickness(0, 7, 0, 5) }; AutomationProperties.SetName(box, text); AutomationProperties.SetHelpText(box, help); return box; }
    public static ComboBox Choice(string name) { var box = new ComboBox { DisplayMemberPath = nameof(CompanionChoice.Label), SelectedValuePath = nameof(CompanionChoice.Id), Margin = new Thickness(0, 2, 0, 3) }; AutomationProperties.SetName(box, name); return box; }
    public static TextBox Field(string name, int maxLength) { var box = new TextBox { MaxLength = maxLength }; AutomationProperties.SetName(box, name); box.ToolTip = name; return box; }
    public static Border Card(UIElement content) { var border = new Border { Child = content, Padding = new Thickness(10), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 7, 0, 5) }; border.SetResourceReference(Border.BackgroundProperty, "Surface"); return border; }
    public static Border SceneBorder(UIElement scene) { var border = new Border { Child = scene, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), ClipToBounds = true, Margin = new Thickness(0, 5, 0, 6) }; border.SetResourceReference(Border.BorderBrushProperty, "Stroke"); return border; }
    public static Image Image(ImageSource source, double size) { var image = new Image { Source = source, Width = size, Height = size, Stretch = Stretch.Uniform, SnapsToDevicePixels = true, UseLayoutRounding = true, IsHitTestVisible = false }; RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor); return image; }
}
