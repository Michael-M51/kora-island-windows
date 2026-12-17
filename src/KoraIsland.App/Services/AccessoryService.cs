using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using KoraIsland.Core;
using Windows.Devices.Enumeration;
using Windows.Devices.Bluetooth;
using Windows.Devices.Power;
using Windows.Gaming.Input;
using Windows.System.Power;

namespace KoraIsland.App.Services;

internal sealed class AccessoryService : IDisposable
{
    private const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    private const string ContainerKey = "System.Devices.ContainerId";
    private const string NodeSelector = "System.Devices.DeviceInstanceId:~<\"BTHENUM\\\" OR System.Devices.DeviceInstanceId:~<\"BTHLE\\\" OR System.Devices.DeviceInstanceId:~<\"BTHLEDEVICE\\\"";
    private readonly Dispatcher _dispatcher;
    private readonly AccessoryBoard _board = new();
    private readonly Dictionary<string, Dictionary<string, object>> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, object>> _endpoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _nodeContainers = new(StringComparer.OrdinalIgnoreCase);
    private DeviceWatcher? _nodeWatcher, _endpointWatcher;
    private DispatcherTimer? _controllerPoll;
    private EventHandler<RawGameController>? _controllerAddedHandler, _controllerRemovedHandler;
    private readonly Dictionary<string, string> _controllerIds = new(StringComparer.OrdinalIgnoreCase);
    private bool _enabled, _disposed;
    private int _generation;
    public IReadOnlyList<Accessory> Devices => _board.Devices;
    public event Action? Changed;
    public AccessoryService(Dispatcher dispatcher) => _dispatcher = dispatcher;

    public void SetEnabled(bool enabled)
    {
        if (_disposed || _enabled == enabled) return;
        _enabled = enabled;
        if (!enabled) { Stop(); return; }
        int generation = ++_generation;
        try
        {
            _nodeWatcher = DeviceInformation.CreateWatcher(NodeSelector,
                new[] { BatteryKey, ContainerKey, "System.ItemNameDisplay" }, DeviceInformationKind.Device);
            _nodeWatcher.Added += NodeAdded; _nodeWatcher.Updated += NodeUpdated; _nodeWatcher.Removed += NodeRemoved;
            _nodeWatcher.Start();
            string selector = BluetoothDevice.GetDeviceSelectorFromPairingState(true) + " OR " + BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
            _endpointWatcher = DeviceInformation.CreateWatcher(selector,
                new[] { "System.Devices.Aep.IsConnected", "System.Devices.Aep.ContainerId", "System.Devices.Aep.Category" },
                DeviceInformationKind.AssociationEndpoint);
            _endpointWatcher.Added += EndpointAdded; _endpointWatcher.Updated += EndpointUpdated; _endpointWatcher.Removed += EndpointRemoved; _endpointWatcher.Start();
            _controllerAddedHandler = (sender, controller) => Post(() => { ReadController(controller, generation); EnsureControllerPoll(generation); }, generation);
            _controllerRemovedHandler = (sender, controller) => Post(() => RemoveController(controller, generation), generation);
            RawGameController.RawGameControllerAdded += _controllerAddedHandler;
            RawGameController.RawGameControllerRemoved += _controllerRemovedHandler;
            var controllers = RawGameController.RawGameControllers;
            foreach (var controller in controllers) ReadController(controller, generation);
            if (controllers.Count > 0) EnsureControllerPoll(generation);
        }
        catch (Exception e) { AppLog.Write("Accessories.Start", e); _enabled = false; Stop(); }
    }

    private void NodeAdded(DeviceWatcher sender, DeviceInformation info)
    { if (ReferenceEquals(sender, _nodeWatcher)) { int generation = _generation; Post(() => ApplyNode(info.Id, info.Name, info.Properties), generation); } }
    private void NodeUpdated(DeviceWatcher sender, DeviceInformationUpdate update)
    { if (ReferenceEquals(sender, _nodeWatcher)) { int generation = _generation; Post(() => ApplyNode(update.Id, null, update.Properties), generation); } }
    private void ApplyNode(string id, string? name, IReadOnlyDictionary<string, object> changed)
    {
        if (!_nodes.TryGetValue(id, out var props)) _nodes[id] = props = new(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in changed) props[pair.Key] = pair.Value;
        var container = Container(props);
        if (container is null) return;
        _nodeContainers[id] = container;
        props.TryGetValue(BatteryKey, out var raw);
        int? percent = raw is byte b ? b : raw is int i ? i : raw is uint u ? (int)u : null;
        props.TryGetValue("System.ItemNameDisplay", out var reportedName);
        var old = _board.Devices.FirstOrDefault(d => string.Equals(d.Id, container, StringComparison.OrdinalIgnoreCase));
        string label = name ?? (changed.ContainsKey("System.ItemNameDisplay") ? reportedName as string : null) ?? old?.Name ?? "Device";
        int? freshPercent = changed.ContainsKey(BatteryKey) ? percent : null;
        _board.Apply(new(container, id, label, Classify(label, id), freshPercent, null,
            Connected(container), DateTimeOffset.UtcNow));
        var xboxMatches = _board.Devices.Where(d => d.Id.StartsWith("xbox:", StringComparison.OrdinalIgnoreCase) &&
            d.Kind == AccessoryKind.Controller && string.Equals(d.Name, label, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (xboxMatches.Length == 1)
        {
            string xboxId = xboxMatches[0].Id;
            _board.Merge(xboxId, container);
            foreach (var key in _controllerIds.Where(p => p.Value == xboxId).Select(p => p.Key).ToArray()) _controllerIds[key] = container;
        }
        Publish();
    }
    private void NodeRemoved(DeviceWatcher sender, DeviceInformationUpdate update)
    { if (ReferenceEquals(sender, _nodeWatcher)) { int generation = _generation; Post(() => RemoveNode(update), generation); } }
    private void RemoveNode(DeviceInformationUpdate update)
    {
        if (!_nodeContainers.Remove(update.Id, out var container)) return;
        _nodes.Remove(update.Id);
        bool hasOtherNode = _nodeContainers.Values.Contains(container, StringComparer.OrdinalIgnoreCase);
        if (!hasOtherNode && _board.Devices.FirstOrDefault(d => d.Id == container) is { } old)
            _board.Apply(new(container, update.Id, old.Name, old.Kind, null, null, Connected(container), DateTimeOffset.UtcNow));
        Publish();
    }
    private void EndpointAdded(DeviceWatcher sender, DeviceInformation info)
    { if (ReferenceEquals(sender, _endpointWatcher)) { int generation = _generation; Post(() => ApplyEndpoint(info.Id, info.Properties, info.Name), generation); } }
    private void EndpointUpdated(DeviceWatcher sender, DeviceInformationUpdate update)
    { if (ReferenceEquals(sender, _endpointWatcher)) { int generation = _generation; Post(() => ApplyEndpoint(update.Id, update.Properties, null), generation); } }
    private void EndpointRemoved(DeviceWatcher sender, DeviceInformationUpdate update)
    { if (ReferenceEquals(sender, _endpointWatcher)) { int generation = _generation; Post(() => RemoveEndpoint(update.Id), generation); } }
    private void RemoveEndpoint(string id)
    {
        if (!_endpoints.Remove(id, out var old)) return;
        if (Container(old) is not { } container || _endpoints.Values.Any(p => string.Equals(Container(p), container, StringComparison.OrdinalIgnoreCase) &&
            p.TryGetValue("System.Devices.Aep.IsConnected", out var c) && c is true)) return;
        if (_board.Devices.FirstOrDefault(d => string.Equals(d.Id, container, StringComparison.OrdinalIgnoreCase)) is { } device)
            _board.Apply(new(container, id, device.Name, device.Kind, null, null, false, DateTimeOffset.UtcNow));
        Publish();
    }
    private void ApplyEndpoint(string id, IReadOnlyDictionary<string, object> changed, string? name)
    {
        if (!_endpoints.TryGetValue(id, out var props)) _endpoints[id] = props = new(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in changed) props[pair.Key] = pair.Value;
        string? container = Container(props);
        if (container is null) return;
        bool connected = props.TryGetValue("System.Devices.Aep.IsConnected", out var value) && value is bool b && b;
        var old = _board.Devices.FirstOrDefault(d => string.Equals(d.Id, container, StringComparison.OrdinalIgnoreCase));
        if (old is null) return;
        string category = props.TryGetValue("System.Devices.Aep.Category", out var c) ? c?.ToString() ?? "" : "";
        _board.Apply(new(container, id, name ?? old.Name, Kind(category, old.Kind), null, null, connected, DateTimeOffset.UtcNow));
        Publish();
    }
    private void ReadControllers(int generation)
    {
        foreach (var controller in RawGameController.RawGameControllers) ReadController(controller, generation);
    }
    private void RemoveController(RawGameController controller, int generation)
    {
        string key = controller.NonRoamableId;
        if (_controllerIds.Remove(key, out var id))
        {
            if (id.StartsWith("xbox:", StringComparison.OrdinalIgnoreCase)) _board.Remove(id);
            else if (_board.Devices.FirstOrDefault(d => d.Id == id) is { } device)
                _board.Apply(new(id, id, device.Name, device.Kind, null, null, Connected(id), DateTimeOffset.UtcNow));
        }
        else _board.Remove("xbox:" + key);
        if (RawGameController.RawGameControllers.Count == 0) { _controllerPoll?.Stop(); _controllerPoll = null; }
        Publish();
    }
    private void ReadController(RawGameController controller, int generation)
    {
        if (!_enabled || generation != _generation) return;
        try
        {
            BatteryReport? report = controller.TryGetBatteryReport();
            if (report is null || report.Status == BatteryStatus.NotPresent) return;
            int? percent = report.FullChargeCapacityInMilliwattHours is > 0 and var full &&
                report.RemainingCapacityInMilliwattHours is { } remaining
                ? (int)Math.Round(100.0 * remaining / full) : null;
            string id = "xbox:" + controller.NonRoamableId;
            var matches = _board.Devices.Where(d => d.Kind == AccessoryKind.Controller &&
                string.Equals(d.Name, controller.DisplayName, StringComparison.OrdinalIgnoreCase) && !d.Id.StartsWith("xbox:", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 1) id = matches[0].Id;
            _controllerIds[controller.NonRoamableId] = id;
            _board.Apply(new(id, id, controller.DisplayName, AccessoryKind.Controller, percent,
                report.Status == BatteryStatus.Charging, true, DateTimeOffset.UtcNow));
            Publish();
        }
        catch (Exception e) { AppLog.Write("Accessories.Controller", e); }
    }
    private void EnsureControllerPoll(int generation)
    {
        if (_controllerPoll is not null || !_enabled || generation != _generation) return;
        _controllerPoll = new DispatcherTimer(TimeSpan.FromMinutes(2), DispatcherPriority.Background,
            (_, _) => { if (_enabled && generation == _generation) ReadControllers(generation); }, _dispatcher);
        _controllerPoll.Start();
    }
    private bool Connected(string container) => _endpoints.Values.Any(p =>
        string.Equals(Container(p), container, StringComparison.OrdinalIgnoreCase) &&
        p.TryGetValue("System.Devices.Aep.IsConnected", out var connected) && connected is true);
    private static string? Container(IReadOnlyDictionary<string, object> props)
    {
        if (!props.TryGetValue(ContainerKey, out var value)) props.TryGetValue("System.Devices.Aep.ContainerId", out value);
        return value switch { Guid guid => guid.ToString("D"), string text when Guid.TryParse(text, out var guid) => guid.ToString("D"), _ => null };
    }
    private static AccessoryKind Classify(string name, string id)
    {
        string value = (name + " " + id).ToLowerInvariant();
        if (value.Contains("headphone") || value.Contains("headset") || value.Contains("audio")) return AccessoryKind.Headphones;
        if (value.Contains("mouse")) return AccessoryKind.Mouse;
        if (value.Contains("keyboard")) return AccessoryKind.Keyboard;
        if (value.Contains("controller") || value.Contains("gamepad")) return AccessoryKind.Controller;
        return AccessoryKind.Other;
    }
    private static AccessoryKind Kind(string category, AccessoryKind fallback) => category switch
    {
        "Audio.Headphone" => AccessoryKind.Headphones,
        "Input.Mouse" => AccessoryKind.Mouse,
        "Input.Keyboard" => AccessoryKind.Keyboard,
        "Input.Gaming" => AccessoryKind.Controller,
        _ => fallback
    };
    private void Post(Action action, int generation)
    {
        if (_dispatcher.HasShutdownStarted) return;
        _ = _dispatcher.InvokeAsync(() => { if (_enabled && generation == _generation) action(); }, DispatcherPriority.Background);
    }
    private void Publish() { if (_dispatcher.HasShutdownStarted) return; Changed?.Invoke(); }
    private void Stop()
    {
        _generation++;
        if (_nodeWatcher is not null)
        {
            _nodeWatcher.Added -= NodeAdded; _nodeWatcher.Updated -= NodeUpdated; _nodeWatcher.Removed -= NodeRemoved;
            try { _nodeWatcher.Stop(); } catch { }
        }
        if (_endpointWatcher is not null)
        {
            _endpointWatcher.Added -= EndpointAdded; _endpointWatcher.Updated -= EndpointUpdated; _endpointWatcher.Removed -= EndpointRemoved;
            try { _endpointWatcher.Stop(); } catch { }
        }
        _nodeWatcher = _endpointWatcher = null;
        if (_controllerAddedHandler is not null) RawGameController.RawGameControllerAdded -= _controllerAddedHandler;
        if (_controllerRemovedHandler is not null) RawGameController.RawGameControllerRemoved -= _controllerRemovedHandler;
        _controllerAddedHandler = _controllerRemovedHandler = null;
        _controllerPoll?.Stop(); _controllerPoll = null;
        _nodes.Clear(); _endpoints.Clear(); _nodeContainers.Clear(); _controllerIds.Clear();
    }
    public void Dispose() { if (_disposed) return; _disposed = true; _enabled = false; Stop(); }
}
