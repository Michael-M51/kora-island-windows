using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace KoraIsland.App.Views;

/// <summary>
/// One setting in a <see cref="SettingsCard"/>: a title and an optional description on the left, the control on
/// the right (or below, when <see cref="Stacked"/>). Clicking the text of a switch row flips the switch, as
/// clicking a checkbox's label would. Drawn by the SettingRow style in Themes/Settings.xaml.
/// </summary>
public class SettingRow : ContentControl
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(nameof(Header), typeof(string), typeof(SettingRow), new PropertyMetadata("", Relabel));
    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingRow), new PropertyMetadata("", Relabel));
    /// <summary>A status line under the description, in the accent color: "Kora Voice is ready".</summary>
    public static readonly DependencyProperty NoteProperty = DependencyProperty.Register(nameof(Note), typeof(string), typeof(SettingRow), new PropertyMetadata("", Relabel));
    /// <summary>The control sits under the text at full width: sliders, long text boxes, lists.</summary>
    public static readonly DependencyProperty StackedProperty = DependencyProperty.Register(nameof(Stacked), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));

    private bool _pressed;

    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string Description { get => (string)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public string Note { get => (string)GetValue(NoteProperty); set => SetValue(NoteProperty, value); }
    public bool Stacked { get => (bool)GetValue(StackedProperty); set => SetValue(StackedProperty, value); }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        Label();
    }

    private static void Relabel(DependencyObject row, DependencyPropertyChangedEventArgs e) => ((SettingRow)row).Label();

    /// <summary>
    /// The row's text is drawn by its template, so a screen reader hears it through the control: an unnamed input
    /// is announced by the row's title, a button by the title and its own words ("Recordings: Open"), each with
    /// the description and status as help.
    /// </summary>
    private void Label()
    {
        if (Content is not Control control) return;
        if (Header.Length > 0 && string.IsNullOrEmpty(AutomationProperties.GetName(control)))
            AutomationProperties.SetName(control, control is ContentControl { Content: string words } ? $"{Header}: {words}" : Header);
        AutomationProperties.SetHelpText(control, string.Join(" ", new[] { Description, Note }.Where(t => t.Length > 0)));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _pressed = Content is ToggleButton { IsMouseOver: false };
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_pressed || e.Handled || Content is not ToggleButton { IsEnabled: true, IsMouseOver: false } toggle) return;
        _pressed = false;
        toggle.IsChecked = toggle.IsChecked != true;
        toggle.Focus();
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); _pressed = false; }
}

/// <summary>
/// A row that opens a deeper page, such as Appearance › Advanced colors: a title, what's there, and a chevron.
/// <see cref="FrameworkElement.Tag"/> names the page. Drawn by the DrillRow style in Themes/Settings.xaml.
/// </summary>
public class DrillRow : Button
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(nameof(Header), typeof(string), typeof(DrillRow), new PropertyMetadata("", Relabel));
    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(nameof(Description), typeof(string), typeof(DrillRow), new PropertyMetadata("", Relabel));

    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string Description { get => (string)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }

    private static void Relabel(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var row = (DrillRow)d;
        AutomationProperties.SetName(row, row.Header);
        AutomationProperties.SetHelpText(row, row.Description);
    }
}
