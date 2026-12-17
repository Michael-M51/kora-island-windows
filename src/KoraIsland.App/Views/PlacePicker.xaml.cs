using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

/// <summary>One saved place as the list shows it.</summary>
public sealed record PlaceRow(SavedPlace Place, int Index, int Count)
{
    public string Number => (Index + 1).ToString();
    public bool CanUp => Index > 0;
    public bool CanDown => Index < Count - 1;
    public Visibility BadgeVisibility => Index == 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>Search-as-you-type city picker with an ordered list of saved places.</summary>
public partial class PlacePicker : UserControl
{
    private readonly List<SavedPlace> _places = new();
    private readonly DispatcherTimer _debounce;
    private CancellationTokenSource? _search;

    public PlacePicker()
    {
        InitializeComponent();
        _debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(280), DispatcherPriority.Background, async (timer, _) => { ((DispatcherTimer)timer!).Stop(); await SearchAsync(); }, Dispatcher);
        _debounce.Stop();
        Render();
    }

    public IReadOnlyList<SavedPlace> Places => _places;
    public bool Here { get => HereCheck.IsChecked == true; set => HereCheck.IsChecked = value; }

    /// <summary>Loads saved places. Older plain-name places are resolved once to their best match.</summary>
    public async Task LoadAsync(IEnumerable<SavedPlace> places, IReadOnlyList<string> legacyNames)
    {
        _places.Clear(); _places.AddRange(places); Render();
        if (_places.Count > 0 || legacyNames.Count == 0) return;
        foreach (var name in legacyNames)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                if ((await OnlineService.SearchPlacesAsync(name, 1, timeout.Token)).FirstOrDefault() is { } match) Add(match, clearSearch: false);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
        }
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        Placeholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _debounce.Stop();
        // Invalidate immediately so Enter cannot accept a result from the previous query.
        var previous = _search;
        _search = null;
        previous?.Cancel();
        HideSuggestions();
        Status("");
        Busy.Visibility = Visibility.Collapsed;
        if (SearchBox.Text.Trim().Length >= 2) _debounce.Start();
    }

    private async Task SearchAsync()
    {
        var query = SearchBox.Text.Trim();
        using var search = _search = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Busy.Visibility = Visibility.Visible;
        try
        {
            var results = (await OnlineService.SearchPlacesAsync(query, 8, search.Token))
                .Where(r => !_places.Any(p => p.SameSpot(r))).Take(6).ToList();
            if (search != _search) return; // a newer search is running
            Suggestions.ItemsSource = results;
            SuggestionsPanel.Visibility = results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Status(results.Count > 0 ? "" : $"No places match \"{query}\".");
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            if (search == _search && !search.IsCancellationRequested) Status("Couldn't reach the weather service. Check your connection.");
            else if (search == _search) Status("The weather service is slow to answer. Try again.");
        }
        finally
        {
            if (search == _search) { _search = null; Busy.Visibility = Visibility.Collapsed; }
        }
    }

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && Suggestions.Items.Count > 0) { FocusSuggestion(0); e.Handled = true; }
        else if (e.Key == Key.Enter && Suggestions.Items.Count > 0 && SuggestionsPanel.Visibility == Visibility.Visible)
        { Add((SavedPlace)Suggestions.Items[0]!); e.Handled = true; }
        else if (e.Key == Key.Escape && SearchBox.Text.Length > 0) { SearchBox.Clear(); e.Handled = true; }
    }

    private void Suggestion_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SavedPlace place }) return;
        int index = Suggestions.Items.IndexOf(place);
        if (e.Key == Key.Up) { if (index == 0) SearchBox.Focus(); else FocusSuggestion(index - 1); e.Handled = true; }
        else if (e.Key == Key.Down && index < Suggestions.Items.Count - 1) { FocusSuggestion(index + 1); e.Handled = true; }
        else if (e.Key == Key.Escape) { SearchBox.Focus(); HideSuggestions(); e.Handled = true; }
    }

    private void FocusSuggestion(int index)
    {
        // Each item's container holds the template's root, the row button.
        if (Suggestions.ItemContainerGenerator.ContainerFromIndex(index) is ContentPresenter container
            && System.Windows.Media.VisualTreeHelper.GetChildrenCount(container) > 0
            && System.Windows.Media.VisualTreeHelper.GetChild(container, 0) is Button row)
            row.Focus();
    }

    private void Suggestion_Click(object sender, RoutedEventArgs e)
    { if (sender is FrameworkElement { Tag: SavedPlace place }) Add(place); }

    private void Add(SavedPlace place, bool clearSearch = true)
    {
        if (_places.Count >= AppSettings.MaxWeatherPlaces) { Status($"Up to {AppSettings.MaxWeatherPlaces} places. Remove one to add another."); return; }
        if (!_places.Any(p => p.SameSpot(place))) _places.Add(place);
        if (clearSearch) { SearchBox.Clear(); SearchBox.Focus(); }
        Render();
    }

    private void Up_Click(object sender, RoutedEventArgs e) => Move(sender, -1);
    private void Down_Click(object sender, RoutedEventArgs e) => Move(sender, +1);
    private void Move(object sender, int by)
    {
        if (sender is not FrameworkElement { Tag: int i } || i + by < 0 || i + by >= _places.Count) return;
        (_places[i], _places[i + by]) = (_places[i + by], _places[i]);
        Render();
    }
    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: int i } && i < _places.Count) { _places.RemoveAt(i); Render(); }
    }

    private void Render()
    {
        PlacesList.ItemsSource = _places.Select((p, i) => new PlaceRow(p, i, _places.Count)).ToList();
        EmptyState.Visibility = _places.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = _places.Count == 0 ? "" : $"{_places.Count} / {AppSettings.MaxWeatherPlaces}";
    }

    private void HideSuggestions() { SuggestionsPanel.Visibility = Visibility.Collapsed; Suggestions.ItemsSource = null; }
    private void Status(string text) { SearchStatus.Text = text; SearchStatus.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }
}
