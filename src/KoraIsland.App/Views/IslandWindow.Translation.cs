using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

public partial class IslandWindow
{
    internal bool TranslationLanguageMenuOpen => LiveLanguagePopup.IsOpen;
    private bool _languageMenuEnabledInteraction;

    private void LiveLanguage_Click(object sender, RoutedEventArgs e)
    {
        if (!_app.ViewModel.CanChangeLiveTarget) return;
        _languageMenuEnabledInteraction = !_interactive;
        if (_languageMenuEnabledInteraction) EnableInteraction();
        LiveLanguageSearch.Text = "";
        FilterLiveLanguages();
        LiveLanguagePopup.IsOpen = true;
    }

    private void LiveLanguage_Opened(object? sender, EventArgs e)
    {
        _hover.Stop(); _leave.Stop();
        Dispatcher.InvokeAsync(() =>
        {
            if (!TranslationLanguageMenuOpen) return;
            LiveLanguageSearch.Focus();
            LiveLanguageSearch.SelectAll();
            if (LiveLanguageList.SelectedItem is { } selected) LiveLanguageList.ScrollIntoView(selected);
        }, DispatcherPriority.Input);
    }

    private void LiveLanguage_Closed(object? sender, EventArgs e)
    {
        if (_languageMenuEnabledInteraction)
        {
            _languageMenuEnabledInteraction = false;
            EndInteraction();
        }
        if (!IsMouseOver && !_closed) StartLeave();
    }

    private void LiveLanguageSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (LiveLanguageList is not null) FilterLiveLanguages();
    }

    private void FilterLiveLanguages()
    {
        var query = LiveLanguageSearch.Text.Trim();
        var matches = TranslationLanguages.All.Where(language =>
            language.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || language.Native.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || language.Code.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        LiveLanguageList.ItemsSource = matches;
        LiveLanguageList.SelectedItem = matches.FirstOrDefault(language => language.Code == _app.Live?.Target) ?? matches.FirstOrDefault();
        LiveLanguageEmpty.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ChooseLiveLanguage()
    {
        if (LiveLanguageList.SelectedItem is not TranslationLanguage language) return;
        LiveLanguagePopup.IsOpen = false;
        _ = _app.GuardAsync(() => _app.ChangeLiveTargetAsync(language.Code));
    }

    private void LiveLanguageList_Click(object sender, MouseButtonEventArgs e)
    {
        var item = ItemsControl.ContainerFromElement(LiveLanguageList, e.OriginalSource as DependencyObject);
        if (item is not ListBoxItem { Content: TranslationLanguage language }) return;
        LiveLanguageList.SelectedItem = language;
        ChooseLiveLanguage();
        e.Handled = true;
    }

    private void LiveLanguage_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { LiveLanguagePopup.IsOpen = false; e.Handled = true; }
        else if (e.Key == Key.Enter) { ChooseLiveLanguage(); e.Handled = true; }
        else if (e.Key is Key.Down or Key.Up && LiveLanguageSearch.IsKeyboardFocusWithin && LiveLanguageList.Items.Count > 0)
        {
            LiveLanguageList.SelectedIndex = e.Key == Key.Down ? 0 : LiveLanguageList.Items.Count - 1;
            LiveLanguageList.ScrollIntoView(LiveLanguageList.SelectedItem);
            LiveLanguageList.UpdateLayout();
            if (LiveLanguageList.ItemContainerGenerator.ContainerFromIndex(LiveLanguageList.SelectedIndex) is ListBoxItem item) item.Focus();
            e.Handled = true;
        }
    }

    private void LiveLanguage_Wheel(object sender, MouseWheelEventArgs e) => e.Handled = true;
}
