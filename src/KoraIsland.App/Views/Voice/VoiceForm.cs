using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace KoraIsland.App.Views.Voice;

/// <summary>A choice in a voice page's drop-down: the engine's value and the label Kora shows.</summary>
internal sealed record Option(string Id, string Label);

/// <summary>
/// Builds a voice settings page top to bottom in the Settings window's layout, so every page reads the same:
/// a section label, then a card of rows. Controls report changes through callbacks; the page decides whether
/// a change is the user's. Styles come from Themes/Settings.xaml once the page is in the window.
/// </summary>
internal sealed class VoiceForm
{
    private SettingsCard? _card;
    private readonly bool _group, _continues;

    /// <summary>A page: sections, each a card of rows.</summary>
    /// <param name="continues">This form goes on from another one, so its first section is spaced like any other.</param>
    public VoiceForm(bool continues = false) { Panel = new StackPanel(); _continues = continues; }

    /// <summary>Rows inside another card, shown or hidden together.</summary>
    private VoiceForm(SettingsCard group) { Panel = group; _card = group; _group = true; }

    public Panel Panel { get; }

    public static void Use(FrameworkElement element, string style) => element.SetResourceReference(FrameworkElement.StyleProperty, style);

    /// <summary>Adds something to the page itself, after the current card.</summary>
    public T Add<T>(T element) where T : UIElement
    {
        if (_group) return AddRow(element);
        _card = null;
        Panel.Children.Add(element);
        return element;
    }

    /// <summary>Adds a row to the current card, starting a card if there is none.</summary>
    public T AddRow<T>(T row) where T : UIElement
    {
        if (_card is null) { _card = new SettingsCard(); Panel.Children.Add(_card); }
        _card.Children.Add(row);
        return row;
    }

    public TextBlock Section(string title)
    {
        var label = new TextBlock { Text = title.ToUpperInvariant() };
        Use(label, "CardLabel");
        // The first thing on the page sits right under the page title; a hidden banner above it doesn't count.
        if (!_continues && Panel.Children.OfType<UIElement>().All(c => c.Visibility == Visibility.Collapsed)) label.Margin = new Thickness(4, 0, 0, 9);
        return Add(label);
    }

    /// <summary>A note on the page, between cards.</summary>
    public TextBlock Note(string text)
    {
        var note = new TextBlock { Text = text };
        Use(note, "PageNote");
        return Add(note);
    }

    public SettingRow Row(string header, UIElement? control = null, string? hint = null, bool stacked = false) =>
        AddRow(new SettingRow { Header = header, Description = hint ?? "", Content = control, Stacked = stacked });

    /// <summary>Rows that belong to the row above and can be hidden together, like a paste script's settings.</summary>
    public VoiceForm Group()
    {
        var group = new SettingsCard { Fill = null };
        AddRow(group);
        return new VoiceForm(group);
    }

    public CheckBox Toggle(string label, Action<bool> changed, string? hint = null)
    {
        var box = new CheckBox();
        Use(box, "Switch");
        box.Checked += (_, _) => changed(true);
        box.Unchecked += (_, _) => changed(false);
        Row(label, box, hint);
        return box;
    }

    public ComboBox Choice(string label, Action<string> changed, string? hint = null, bool editable = false)
    {
        var box = new ComboBox { DisplayMemberPath = nameof(Option.Label), SelectedValuePath = nameof(Option.Id), IsEditable = editable, Width = 260 };
        box.SelectionChanged += (_, _) => { if (box.SelectedValue is string id) changed(id); };
        Row(label, box, hint);
        return box;
    }

    /// <summary>A slider that reports once the value settles, not on every pixel of a drag.</summary>
    public Slider Slider(string label, double min, double max, double step, Func<double, string> format, Action<double> committed, string? hint = null)
    {
        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        var slider = new Slider { Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 5, TickFrequency = step, IsSnapToTickEnabled = true, Margin = new Thickness(-6, 0, 0, 0) };
        AutomationProperties.SetName(slider, label);
        var value = new TextBlock { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        value.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        Grid.SetColumn(value, 1);
        line.Children.Add(slider); line.Children.Add(value);
        Row(label, line, hint, stacked: true);
        var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        settle.Tick += (_, _) => { settle.Stop(); committed(slider.Value); };
        slider.ValueChanged += (_, e) =>
        {
            value.Text = format(e.NewValue);
            settle.Stop(); settle.Start();
        };
        value.Text = format(slider.Value);
        // Setting Value from code also raises ValueChanged; pages call Quiet to set it without committing.
        slider.Tag = settle;
        return slider;
    }

    /// <summary>Sets a slider from the engine without reporting it back.</summary>
    public static void Quiet(Slider slider, double value)
    {
        slider.Value = value;
        (slider.Tag as DispatcherTimer)?.Stop();
    }

    /// <summary>A text field under its label, at full width. Reports on Enter or when focus leaves, and only when the text changed.</summary>
    public TextBox Text(string label, Action<string> committed, string? hint = null, bool multiline = false)
    {
        var box = Field(committed, multiline);
        Row(label, box, hint, stacked: true);
        return box;
    }

    /// <summary>A short number beside its label, with its unit.</summary>
    public TextBox Number(string label, Action<string> committed, string? hint = null, string? unit = null)
    {
        var box = Field(committed, multiline: false);
        Use(box, "NumberBox");
        box.Tag = unit;
        Row(label, box, hint);
        return box;
    }

    private static TextBox Field(Action<string> committed, bool multiline)
    {
        var box = new TextBox { AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = multiline ? 96 : 34, VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center };
        string last = "";
        box.GotKeyboardFocus += (_, _) => last = box.Text;
        void Commit() { if (box.Text != last) { last = box.Text; committed(box.Text); } }
        box.LostKeyboardFocus += (_, _) => Commit();
        if (!multiline) box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        return box;
    }

    /// <summary>A button, into a row of buttons or on its own row.</summary>
    public Button Button(string text, Action click, Panel? into = null, bool accent = false)
    {
        var button = new Button { Content = text };
        if (accent) Use(button, "PrimaryButton");
        button.Click += (_, _) => click();
        if (into is null) { Buttons(null).Children.Add(button); return button; }
        if (into.Children.Count > 0) button.Margin = new Thickness(8, 0, 0, 0);
        into.Children.Add(button);
        return button;
    }

    /// <summary>A row of buttons; with a header it sits beside it, otherwise on a row of its own.</summary>
    public StackPanel Buttons(string? header, string? hint = null)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        if (header is not null) { Row(header, buttons, hint); return buttons; }
        var block = new Border { Child = buttons };
        Use(block, "CardBlock");
        AddRow(block);
        return buttons;
    }

    public static IEnumerable<Option> Options(params (string Id, string Label)[] items)
    {
        foreach (var (id, label) in items) yield return new Option(id, label);
    }
}
