using System.Text.Json;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.Core;

/// <summary>Raw sensor values as the library reported them, written by the Probe tool.</summary>
public sealed record Recording(
    DateTimeOffset Time, bool Elevated, string? PawnIoVersion, double OpenMs, double CpuMsPerRead, List<RecordedDevice> Devices)
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static Recording Load(string path) =>
        JsonSerializer.Deserialize<Recording>(File.ReadAllText(path)) ?? throw new JsonException($"{path} is empty.");

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Options));
}

public sealed record RecordedDevice(string Type, string Name, string? Parent, List<double> ReadMs, List<RecordedSensor> Sensors);

public sealed record RecordedSensor(string Type, string Name, string Id, List<float?> Values);

/// <summary>Plays a recording in a loop, so the app and the tests run without admin rights or the driver.</summary>
public sealed class ReplaySensorSource : ISensorSource
{
    readonly Dictionary<DeviceGroup, List<(SensorInfo Sensor, List<float?> Values)>> _sensors = [];
    readonly Dictionary<DeviceGroup, int> _position = [];

    public ReplaySensorSource(Recording recording)
    {
        foreach (RecordedDevice device in recording.Devices)
        {
            if (!Enum.TryParse(device.Type, out HardwareType type) || SensorRules.GroupOf(type) is not { } group) continue;
            if (group == DeviceGroup.Network && !IsConnected(device)) continue;

            if (!_sensors.TryGetValue(group, out var list)) _sensors[group] = list = [];
            foreach (RecordedSensor s in device.Sensors)
            {
                bool shared = device.Sensors.Count(o => o.Id == s.Id) > 1;
                list.Add((SensorRules.Describe(s.Id, shared, s.Name, Enum.Parse<SensorType>(s.Type), group, device.Name), s.Values));
            }
        }
    }

    /// <summary>A recording does not say which adapters were connected, so go by traffic. Virtual switches carry a few kilobytes.</summary>
    static bool IsConnected(RecordedDevice device) =>
        !SensorRules.IsFilterLayer(device.Name) && device.Sensors.Any(s => s.Type == nameof(SensorType.Data) && s.Values.Any(gigabytes => gigabytes > 0.01f));

    public void Open(DeviceGroup group) { }

    public IReadOnlyList<SensorReading> Read(DeviceGroup group)
    {
        if (!_sensors.TryGetValue(group, out var sensors)) return [];
        int position = _position.GetValueOrDefault(group);
        _position[group] = position + 1;
        return [.. sensors.Select(s => new SensorReading(s.Sensor,
            s.Values.Count == 0 ? null : SensorRules.Clean(s.Sensor, s.Values[position % s.Values.Count])))];
    }

    public void Dispose() { }
}
