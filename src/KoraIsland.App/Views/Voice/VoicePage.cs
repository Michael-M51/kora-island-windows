using System;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views.Voice;

/// <summary>
/// A Settings > Voice page. Reads the engine's settings when shown or reconnected, and sends each change
/// straight to the engine; the engine validates and saves. Changes raised while the page is filling its own
/// controls are ignored so loading never writes anything back.
/// </summary>
internal abstract class VoicePage : UserControl
{
    private Action<string>? _report;
    /// <summary>A count, not a flag: reloads can overlap (a reconnect while the page is filling).</summary>
    private int _filling;
    private readonly Border _offline;
    private readonly TextBlock _offlineText;
    protected VoiceForm Form { get; } = new();
    protected AppController App { get; private set; } = null!;
    protected VoiceApi Api => App.Dictation.Api;
    protected VoiceSettings Settings { get; private set; } = new();

    protected VoicePage()
    {
        // Shown instead of working controls while the engine is off or starting.
        _offlineText = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var icon = new TextBlock { Text = "", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        var message = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        message.Children.Add(icon); message.Children.Add(_offlineText);
        _offline = new Border { Child = message, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 18) };
        VoiceForm.Use(_offline, "Banner");
        var root = new StackPanel();
        root.Children.Add(_offline);
        root.Children.Add(Form.Panel);
        Content = root;
    }

    public abstract string Title { get; }
    public abstract string Subtitle { get; }

    public void Attach(AppController app, Action<string> report)
    {
        App = app; _report = report;
        Build();
    }

    /// <summary>Creates the controls once; <see cref="FillAsync"/> sets their values.</summary>
    protected abstract void Build();
    protected abstract Task FillAsync();

    public async Task ReloadAsync()
    {
        if (!App.Dictation.Connected)
        {
            _offlineText.Text = !App.Dictation.Enabled
                ? "Voice dictation is off. Turn it on in Island > Modules to change these settings."
                : App.Dictation.EnginePath is null ? "This build is missing Kora Voice. Install a build that includes it to use dictation."
                : "Kora Voice is starting. These settings appear once it's ready.";
            _offline.Visibility = Visibility.Visible; Form.Panel.IsEnabled = false;
            return;
        }
        // Handlers ignore changes during a fill. Prevent edits until all overlapping fills finish.
        _offline.Visibility = Visibility.Collapsed; Form.Panel.IsEnabled = false;
        _filling++;
        try { Settings = await Api.SettingsAsync(); await FillAsync(); }
        catch (VoiceEngineException e) { Report(e.Message); }
        finally { _filling--; Form.Panel.IsEnabled = !Filling && App.Dictation.Connected; }
    }

    /// <summary>True while the page is setting its own controls; change handlers return early.</summary>
    protected bool Filling => _filling > 0;

    protected void Report(string message) => _report?.Invoke(message);

    /// <summary>Sends a user's change. A refusal is shown and the page reloads so it shows what the engine kept.</summary>
    protected async void Apply(string method, object? parameters = null, bool reload = false)
    {
        if (Filling) return;
        try
        {
            await Api.SetAsync(method, parameters);
            Report("");
            if (reload) await ReloadAsync();
        }
        catch (VoiceEngineException e) { Report(e.Message); await ReloadAsync(); }
    }

    /// <summary>Runs an action that returns something, reporting a failure instead of throwing.</summary>
    protected async Task<T?> TryAsync<T>(Func<Task<T>> action) where T : class
    {
        try { return await action(); }
        catch (VoiceEngineException e) { Report(e.Message); return null; }
    }

    protected async Task<bool> TryAsync(Func<Task> action)
    {
        try { await action(); Report(""); return true; }
        catch (VoiceEngineException e) { Report(e.Message); return false; }
    }

    public virtual void OnEngineEvent(string name, JsonElement payload) { }

    /// <summary>Selects a value, adding it to the list first when the engine holds one Kora doesn't offer.</summary>
    protected static void Select(ComboBox box, string? id)
    {
        box.SelectedValue = id;
        if (box.SelectedItem is null && box.IsEditable) box.Text = id ?? "";
    }
}
