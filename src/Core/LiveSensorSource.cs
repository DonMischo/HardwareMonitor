using System.Diagnostics;
using System.Net.NetworkInformation;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.Core;

/// <summary>Reads this PC's sensors. Drives need admin rights; CPU temperature, power and board sensors also need PawnIO.</summary>
public sealed class LiveSensorSource : ISensorSource, IFanChip
{
    readonly Computer _computer = new();
    /// <summary>One per group, because a group may be opened while another one is read.</summary>
    readonly Dictionary<ISensor, SensorInfo>[] _known = [.. Enum.GetValues<DeviceGroup>().Select(_ => new Dictionary<ISensor, SensorInfo>())];
    readonly HashSet<string> _failing = [];
    readonly Lock _openLock = new();
    bool _isOpen;
    volatile HashSet<string>? _connected;
    volatile NuvotonFans? _fans;

    public LiveSensorSource()
    {
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
    }

    public void Open(DeviceGroup group)
    {
        lock (_openLock)
        {
            if (!_isOpen)
            {
                _computer.Open();
                _isOpen = true;
            }
            if (group == DeviceGroup.Board) _fans = null;
            Enable(group, false); // Does nothing the first time.
            _known[(int)group].Clear();
            Enable(group, true);
            if (group == DeviceGroup.Board) _fans = NuvotonFans.Find(_computer);
        }
        // Loads and speeds compare two reads, so the first one is wrong: drives report 100 % activity.
        foreach (IHardware hardware in Devices(group)) TryUpdate(hardware);
    }

    void Enable(DeviceGroup group, bool on)
    {
        switch (group)
        {
            case DeviceGroup.Cpu: _computer.IsCpuEnabled = on; break;
            case DeviceGroup.Gpu: _computer.IsGpuEnabled = on; break;
            case DeviceGroup.Network: _computer.IsNetworkEnabled = on; break;
            case DeviceGroup.Storage: _computer.IsStorageEnabled = on; break;
            case DeviceGroup.Board: _computer.IsMotherboardEnabled = on; break;
            case DeviceGroup.Memory: _computer.IsMemoryEnabled = on; break;
        }
    }

    public IReadOnlyList<SensorReading> Read(DeviceGroup group)
    {
        var readings = new List<SensorReading>();
        Dictionary<ISensor, SensorInfo> known = _known[(int)group];
        foreach (IHardware hardware in Devices(group))
        {
            bool ok = TryUpdate(hardware);
            ISensor[] sensors = hardware.Sensors;
            foreach (ISensor sensor in sensors)
            {
                if (!known.TryGetValue(sensor, out SensorInfo? info))
                {
                    string id = sensor.Identifier.ToString();
                    bool shared = sensors.Count(s => s.Identifier.ToString() == id) > 1;
                    info = SensorRules.Describe(id, shared, sensor.Name, sensor.SensorType, group, hardware.Name);
                    known[sensor] = info;
                }
                readings.Add(new SensorReading(info, ok ? SensorRules.Clean(info, sensor.Value) : null));
            }
        }
        return readings;
    }

    IReadOnlyList<string> IFanChip.Fans => _fans?.Fans ?? [];
    FanRegisters? IFanChip.Read(string fan) => _fans?.Read(fan);
    bool IFanChip.Write(string fan, FanRegisters content) => _fans?.Write(fan, content) ?? false;

    IEnumerable<IHardware> Devices(DeviceGroup group)
    {
        foreach (IHardware hardware in _computer.Hardware)
        {
            if (SensorRules.GroupOf(hardware.HardwareType) != group) continue;
            if (group == DeviceGroup.Network && !IsConnected(hardware)) continue;
            yield return hardware;
            foreach (IHardware sub in hardware.SubHardware) yield return sub;
        }
    }

    /// <summary>One broken device must not take the others in its group down.</summary>
    bool TryUpdate(IHardware hardware)
    {
        string id = hardware.Identifier.ToString();
        try
        {
            hardware.Update();
            lock (_failing) _failing.Remove(id);
            return true;
        }
        catch (Exception e)
        {
            lock (_failing)
                if (_failing.Add(id)) Trace.TraceWarning($"{hardware.Name} could not be read: {e.Message}");
            return false;
        }
    }

    bool IsConnected(IHardware adapter)
    {
        if (SensorRules.IsFilterLayer(adapter.Name)) return false;
        HashSet<string> connected = _connected ??= FindConnected();
        // The library's id is "/nic/" followed by the adapter's id with escaped braces.
        return connected.Contains(Uri.UnescapeDataString(adapter.Identifier.ToString()));
    }

    /// <summary>Adapters with a gateway are the ones that carry traffic. This leaves out virtual switches.</summary>
    static HashSet<string> FindConnected()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
                .Select(n => $"/nic/{n.Id}")];
        }
        catch (NetworkInformationException)
        {
            return []; // Happens while an adapter is changing. The change event triggers another look.
        }
    }

    void OnNetworkChanged(object? sender, EventArgs e) => _connected = null;

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        lock (_openLock)
            if (_isOpen) _computer.Close();
    }
}
