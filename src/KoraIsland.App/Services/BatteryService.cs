using System;
using System.Windows.Threading;
using KoraIsland.App.Platform;

namespace KoraIsland.App.Services;
internal sealed record BatterySnapshot(bool Present, int? Percent, bool PluggedIn, bool Charging, uint? SecondsRemaining)
{
    public string Summary => !Present ? "No battery detected" :
        (Percent is null ? "Battery level unavailable" : $"Battery {Percent}%")
        + (Charging ? " · Charging" : PluggedIn ? " · Plugged in" : " · On battery");
}
internal sealed class BatteryService : IDisposable
{
    private readonly DispatcherTimer _timer;
    private bool _enabled;
    public BatterySnapshot Current { get; private set; } = new(false, null, false, false, null);
    public event Action<BatterySnapshot, BatterySnapshot>? Changed;
    public BatteryService(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(60), DispatcherPriority.Background, (_, _) => Refresh(), dispatcher);
        _timer.Stop();
    }
    public void SetEnabled(bool enabled)
    {
        _enabled = enabled; _timer.Stop();
        if (enabled) Refresh();
    }
    public void Refresh()
    {
        if (!_enabled || !Native.GetSystemPowerStatus(out var power)) return;
        var old = Current;
        bool present = power.BatteryFlag != 255 && (power.BatteryFlag & 128) == 0;
        Current = new(present, power.BatteryLifePercent <= 100 ? power.BatteryLifePercent : null,
            power.AcLineStatus == 1, present && (power.BatteryFlag & 8) != 0,
            power.BatteryLifeTime == uint.MaxValue ? null : power.BatteryLifeTime);
        if (present) _timer.Start(); else _timer.Stop();
        Changed?.Invoke(old, Current);
    }
    public void Dispose() => _timer.Stop();
}
