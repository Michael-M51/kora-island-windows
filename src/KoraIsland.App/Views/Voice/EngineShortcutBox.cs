using System;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views.Voice;

/// <summary>
/// Records one of the engine's shortcuts. With Kora keys (the default) the engine itself listens, so side
/// mouse buttons, modifier-only combos and left/right modifiers all work; with system shortcuts Kora reads
/// the keys and the engine's own shortcuts are paused meanwhile. Kora's shortcuts pause while recording too.
/// A settings row: the label on the left, the keys and Reset on the right.
/// </summary>
internal sealed class EngineShortcutBox : SettingRow
{
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(10);
    private readonly AppController _app;
    private readonly string _bindingId;
    private readonly Action<string> _report;
    private readonly Button _button;
    private readonly DispatcherTimer _timeout;
    private string _binding = "";
    private bool _recording, _engineRecorder;
    // Engine recorder state: the last keyed chord, and a modifier-only chord in case no key follows.
    private string _keyed = "", _modifierOnly = "";

    public event Action<VoiceBinding>? Changed;

    public EngineShortcutBox(AppController app, string bindingId, string label, Action<string> report, string description = "")
    {
        _app = app; _bindingId = bindingId; _report = report;
        // A subclass doesn't pick up the SettingRow style on its own.
        SetResourceReference(StyleProperty, typeof(SettingRow));
        Header = label; Description = description;
        _button = new Button();
        VoiceForm.Use(_button, "KeyButton");
        _button.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, label + " shortcut");
        _button.SetValue(System.Windows.Automation.AutomationProperties.HelpTextProperty, description);
        _button.Click += async (_, _) => { if (_recording) await StopAsync(null); else await StartAsync(); };
        _button.PreviewKeyDown += SystemKeyDown;
        _button.LostKeyboardFocus += async (_, _) => { if (_recording) await StopAsync(null); };
        var reset = new Button { Content = "Reset", Style = (Style)Application.Current.FindResource("QuietButton"), Margin = new Thickness(4, 0, 0, 0) };
        reset.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "Reset " + label + " shortcut");
        reset.Click += async (_, _) => await ResetAsync();
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        controls.Children.Add(_button); controls.Children.Add(reset);
        Content = controls;
        _timeout = new DispatcherTimer { Interval = GiveUpAfter };
        _timeout.Tick += async (_, _) => await StopAsync(null);
        Unloaded += async (_, _) => { if (_recording) await StopAsync(null); };
    }

    /// <summary>Kora keys (the engine's recorder) or system shortcuts (Kora reads the keys).</summary>
    public bool UsesEngineRecorder { get; set; } = true;

    public void Show(string binding) { _binding = binding; if (!_recording) _button.Content = VoiceBindingText.Display(binding); }

    private async Task StartAsync()
    {
        _keyed = _modifierOnly = "";
        _engineRecorder = UsesEngineRecorder;
        _app.SuspendShortcuts(true);
        try
        {
            if (_engineRecorder)
            {
                // Listen before starting: a fast chord can arrive before the reply does.
                _app.Dictation.EngineEvent += OnEngineEvent;
                await _app.Dictation.Api.SetAsync("start_key_recording", new { bindingId = _bindingId });
            }
            else await _app.Dictation.Api.SetAsync("suspend_all_bindings", new { owner = _bindingId });
        }
        catch (VoiceEngineException e)
        {
            _app.Dictation.EngineEvent -= OnEngineEvent; _app.SuspendShortcuts(false);
            _report(e.Message); return;
        }
        _recording = true;
        _button.SetResourceReference(BorderBrushProperty, "Accent");
        _button.Content = _engineRecorder ? "Press the keys or mouse button…" : "Press the keys…";
        _button.Focus();
        _timeout.Start();
    }

    private async void OnEngineEvent(string name, JsonElement payload)
    {
        if (name != "key-capture" || !_recording || VoiceJson.Read<KeyCaptureEvent>(payload) is not { } key) return;
        if (key.IsKeyDown && key.HotkeyString.Length > 0)
        {
            if (key.Key is not null) _keyed = key.HotkeyString; else _modifierOnly = key.HotkeyString;
            _button.Content = VoiceBindingText.Display(key.HotkeyString);
        }
        // Commit on the release of the main key, or of the last modifier when only modifiers were held.
        else if (!key.IsKeyDown && key.Key is not null) await StopAsync(_keyed.Length > 0 ? _keyed : key.HotkeyString);
        else if (!key.IsKeyDown && key.Key is null && key.Modifiers.Count == 0 && _keyed.Length == 0 && _modifierOnly.Length > 0)
            await StopAsync(_modifierOnly);
    }

    /// <summary>
    /// While recording, keys are for the shortcut, not the window: Escape must not close Settings. Escape on its
    /// own cancels. With system shortcuts Kora also reads the chord here; Tab keeps moving focus.
    /// </summary>
    private async void SystemKeyDown(object sender, KeyEventArgs e)
    {
        if (!_recording) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (_engineRecorder)
        {
            e.Handled = true;
            if (key == Key.Escape && modifiers == ModifierKeys.None) await StopAsync(null);
            return;
        }
        if (key == Key.Tab && modifiers == ModifierKeys.None) return;
        e.Handled = true;
        if (key == Key.Escape && modifiers == ModifierKeys.None) { await StopAsync(null); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        if (SystemKeyName(key) is not { } token) return;
        await StopAsync(VoiceBindingText.Compose(modifiers.HasFlag(ModifierKeys.Control), modifiers.HasFlag(ModifierKeys.Alt),
            modifiers.HasFlag(ModifierKeys.Shift), modifiers.HasFlag(ModifierKeys.Windows), token));
    }

    /// <summary>The engine's system-shortcut key names; null for keys it can't register.</summary>
    private static string? SystemKeyName(Key key) => key switch
    {
        >= Key.A and <= Key.Z => key.ToString().ToLowerInvariant(),
        >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
        >= Key.F1 and <= Key.F24 => key.ToString().ToLowerInvariant(),
        Key.Space => "space", Key.Return => "enter", Key.Back => "backspace", Key.Delete => "delete",
        Key.Insert => "insert", Key.Home => "home", Key.End => "end", Key.PageUp => "pageup", Key.PageDown => "pagedown",
        Key.Up => "up", Key.Down => "down", Key.Left => "left", Key.Right => "right", Key.CapsLock => "capslock",
        _ => null
    };

    /// <param name="binding">The chord to save, or null to cancel and keep the current shortcut.</param>
    private async Task StopAsync(string? binding)
    {
        if (!_recording) return;
        _recording = false; _timeout.Stop();
        _app.Dictation.EngineEvent -= OnEngineEvent;
        try
        {
            if (binding is not null) await ApplyAsync(() => _app.Dictation.Api.ChangeBindingAsync(_bindingId, binding));
        }
        finally
        {
            try
            {
                if (_engineRecorder) await _app.Dictation.Api.SetAsync("stop_key_recording", new { bindingId = _bindingId });
                else await _app.Dictation.Api.SetAsync("resume_all_bindings", new { owner = _bindingId });
            }
            catch (VoiceEngineException e) { AppLog.Write("Voice.ShortcutStop", e); }
            _app.SuspendShortcuts(false);
            _button.ClearValue(BorderBrushProperty);
            _button.Content = VoiceBindingText.Display(_binding);
        }
    }

    private Task ResetAsync() => ApplyAsync(() => _app.Dictation.Api.ResetBindingAsync(_bindingId));

    private async Task ApplyAsync(Func<Task<BindingResponse>> change)
    {
        try
        {
            var result = await change();
            if (!result.Success || result.Binding is null) { _report(result.Error ?? "That shortcut couldn't be used."); return; }
            _report("");
            Show(result.Binding.CurrentBinding);
            Changed?.Invoke(result.Binding);
        }
        catch (VoiceEngineException e) { _report(e.Message); }
    }
}
