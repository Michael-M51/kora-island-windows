using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using KoraIsland.App.Services;
using KoraIsland.App.Platform;
using KoraIsland.Core;

namespace KoraIsland.App;

internal sealed partial class AppController
{
    private AtomicJsonStore<string[]>? _accessoryLatchStore;
    private AccessoryAlerts _accessoryAlertState = new();
    public AudioMixerService Mixer { get; private set; } = null!;
    public BrightnessService Brightness { get; private set; } = null!;
    public AccessoryService Accessories { get; private set; } = null!;

    private void InitializeControls(Dispatcher dispatcher)
    {
        Mixer = new(dispatcher);
        Brightness = new(dispatcher);
        Accessories = new(dispatcher);
        _accessoryLatchStore = new(Path.Combine(AppLog.DataDirectory, "accessories.json"));
        try { _accessoryAlertState = new(_accessoryLatchStore.Load(() => Array.Empty<string>()).Value); }
        catch (Exception e) { AppLog.Write("Accessories.Latch", e); }
        Mixer.Changed += () => _window?.RefreshMixerPanel();
        Brightness.Changed += () => _window?.RefreshPanels();
        Accessories.Changed += OnAccessoriesChanged;
        ApplyControlsSettings();
    }

    private void ApplyControlsSettings()
    {
        if (Mixer is null) return;
        Accessories.SetEnabled(Settings.ControlsEnabled && Settings.AccessoriesEnabled);
        UpdateControls();
    }

    private void UpdateControls()
    {
        if (Mixer is null) return;
        bool visible = Settings.ControlsEnabled && State.Expanded && State.Module == IslandModule.Controls && !State.Suppressed;
        Mixer.Watch(visible && Settings.AudioEnabled && Settings.AudioMixerEnabled, Audio.Current.OutputId);
        Brightness.SetVisible(visible && Settings.BrightnessEnabled);
    }

    public void UpdateControlsVisibility() => UpdateControls();
    public void RefreshControls() => Refresh();
    private void DisposeControls()
    {
        if (Mixer is not null) Mixer.Dispose();
        if (Brightness is not null) Brightness.Dispose();
        if (Accessories is not null) Accessories.Dispose();
    }

    public void CycleOutput()
    {
        var next = AudioDevices.Next(Settings.FavoriteOutputs, Audio.Current.Outputs, Audio.Current.OutputId);
        if (next is null) return;
        if (Audio.SetDefault(next.Id, Settings.AudioSwitchCalls))
        {
            Alerts.Push("output", "Output: " + next.Name, "", "♫", 40, TimeSpan.FromSeconds(2.5), IslandModule.Controls);
            Refresh();
        }
    }

    public async void NudgeBrightness(int delta)
    {
        if (!Settings.BrightnessEnabled) return;
        if (Brightness.Displays.Count == 0) await Brightness.RefreshAsync(force: true);
        if (Brightness.Displays.Count == 0) return;
        Native.GetCursorPos(out var point);
        var selected = Brightness.Displays.FirstOrDefault(d => point.X >= d.Bounds.Left && point.X < d.Bounds.Right &&
            point.Y >= d.Bounds.Top && point.Y < d.Bounds.Bottom && d.Range is not null)
            ?? Brightness.Displays.FirstOrDefault(d => d.Range is not null);
        if (selected?.Percent is not { } percent) return;
        int next = Math.Clamp(percent + delta, 0, 100);
        Brightness.Set(selected.Id, next, Settings.BrightnessLinked);
        Alerts.Push("brightness", selected.Name + " " + next + "%", "", "☼", 40, TimeSpan.FromSeconds(2.5), IslandModule.Controls);
        Refresh();
    }

    public void ToggleFavoriteOutput(string id)
    {
        var current = Settings.FavoriteOutputs.ToList();
        bool removed = current.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase)) > 0;
        if (!removed) current.Add(id);
        Settings = (Settings with { FavoriteOutputs = current.ToArray() }).Normalize();
        _ = PersistAsync(); Refresh();
    }

    public void SetAudioSwitchCalls(bool enabled)
    {
        if (Settings.AudioSwitchCalls == enabled) return;
        Settings = Settings with { AudioSwitchCalls = enabled };
        _ = PersistAsync(); Refresh();
    }

    public void SetAccessoryHidden(string id, bool hidden)
    {
        var items = Settings.HiddenAccessories.ToList();
        items.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
        if (hidden) items.Add(id);
        Settings = (Settings with { HiddenAccessories = items.ToArray() }).Normalize();
        _ = PersistAsync(); Refresh();
    }

    public void RenameAccessory(string id, string name)
    {
        var names = Settings.AccessoryNames.ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(name)) names.Remove(id); else names[id] = name.Trim();
        Settings = (Settings with { AccessoryNames = names }).Normalize();
        _ = PersistAsync(); Refresh();
    }

    public void SetBrightnessLinked(bool linked)
    {
        Settings = Settings with { BrightnessLinked = linked };
        _ = PersistAsync(); Refresh();
    }

    private void OnAccessoriesChanged()
    {
        bool changed = false;
        foreach (var device in Accessories.Devices)
        {
            if (Settings.HiddenAccessories.Contains(device.Id, StringComparer.OrdinalIgnoreCase)) continue;
            bool before = _accessoryAlertState.Latched.Contains(device.Id, StringComparer.OrdinalIgnoreCase);
            bool shouldAlert = _accessoryAlertState.ShouldAlert(device.Id, device.Percent,
                device.Connected, device.Charging, Settings.AccessoryLowPercent);
            bool after = _accessoryAlertState.Latched.Contains(device.Id, StringComparer.OrdinalIgnoreCase);
            changed |= before != after;
            if (!Settings.AccessoryAlerts || !shouldAlert) continue;
            string name = Settings.AccessoryNames.TryGetValue(device.Id, out var custom) ? custom : device.Name;
            Alerts.Push("acc-" + device.Id, name + " battery low", device.Percent + "%", "▰", 80,
                TimeSpan.FromSeconds(8), IslandModule.Controls);
        }
        if (changed) SaveAccessoryLatch();
        Refresh();
    }
    private void SaveAccessoryLatch()
    {
        try { _accessoryLatchStore?.Save(_accessoryAlertState.Latched.ToArray()); }
        catch (Exception e) { AppLog.Write("Accessories.Latch.Save", e); }
    }
}
