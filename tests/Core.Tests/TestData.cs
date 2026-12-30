using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.Core.Tests;

static class TestData
{
    public const string NoAdmin = "1-no-admin-no-driver";
    public const string NoDriver = "2-admin-no-driver";
    public const string Full = "3-admin-with-driver";

    public static readonly DateTimeOffset Start = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    public static ReplaySensorSource Replay(string name) =>
        new(Recording.Load(Path.Combine(AppContext.BaseDirectory, "fixtures", $"{name}.json")));

    public static IReadOnlyList<SensorReading> Read(string recording, DeviceGroup group) => Replay(recording).Read(group);

    public static SensorReading Named(this IEnumerable<SensorReading> readings, string name, SensorType type) =>
        readings.First(r => r.Sensor.Name == name && r.Sensor.Type == type);

    public static SensorInfo Sensor(string id = "/s", DeviceGroup group = DeviceGroup.Cpu, SensorType type = SensorType.Temperature,
        string name = "Test", SensorRole role = SensorRole.Live) => new(id, name, type, group, "Device", role);
}

/// <summary>A source whose behaviour each test decides.</summary>
sealed class FakeSource : ISensorSource
{
    public Dictionary<DeviceGroup, int> Reads { get; } = [];
    public Func<DeviceGroup, IReadOnlyList<SensorReading>> OnRead { get; set; } = g => [new(TestData.Sensor($"/{g}", g), 1)];
    public Action<DeviceGroup> OnOpen { get; set; } = _ => { };
    public volatile bool Disposed;

    public void Open(DeviceGroup group) => OnOpen(group);

    public IReadOnlyList<SensorReading> Read(DeviceGroup group)
    {
        Reads[group] = Reads.GetValueOrDefault(group) + 1;
        return OnRead(group);
    }

    public void Dispose() => Disposed = true;
}
