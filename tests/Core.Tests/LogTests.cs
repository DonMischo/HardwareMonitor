using System.Collections.Immutable;
using System.Globalization;
using LibreHardwareMonitor.Hardware;
using static HardwareMonitor.Core.Tests.TestData;

namespace HardwareMonitor.Core.Tests;

public sealed class LogTests : IDisposable
{
    readonly string _folder = Path.Combine(Path.GetTempPath(), $"hwmon-log-{Guid.NewGuid()}");
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }

    static Snapshot At(double second, float? cpu, float other = 3, GroupState memory = GroupState.Ready) => new(Start.AddSeconds(second),
        Enum.GetValues<DeviceGroup>().ToImmutableDictionary(g => g, g => g switch
        {
            DeviceGroup.Cpu => new GroupSnapshot(GroupState.Ready, Start, [new(Sensor("/t", name: "CPU; hot"), cpu), new(Sensor("/hidden", name: "Hidden"), 1)], [], null),
            DeviceGroup.Memory => new GroupSnapshot(memory, Start, memory == GroupState.Ready ? [new(Sensor("/m", g, SensorType.Load, "Used"), other)] : [], [], null),
            _ => new GroupSnapshot(GroupState.Ready, Start, [], [], null)
        }), []);

    static bool Shown(SensorReading r) => r.Sensor.Id != "/hidden";

    [Fact]
    public void Writes_nothing_until_it_is_started_and_nothing_after_it_is_stopped()
    {
        using var log = new SensorLog(_folder, CultureInfo.GetCultureInfo("de-DE"));
        log.Write(At(0, 1));
        Assert.False(Directory.Exists(_folder));
        log.Start(Shown);
        log.Write(At(1, 1, memory: GroupState.Opening)); // The columns are not complete yet.
        log.Write(At(2, 60.25f));
        log.Write(At(3, null));
        string file = log.Stop()!;
        log.Write(At(4, 1));
        string[] lines = File.ReadAllLines(file);
        Assert.Equal("Time;\"Device: CPU; hot Temperature (°C)\";Device: Used Load (%)", lines[0]);
        Assert.Equal([$"{Start.AddSeconds(2).ToLocalTime():yyyy-MM-dd HH:mm:ss};60,25;3", $"{Start.AddSeconds(3).ToLocalTime():yyyy-MM-dd HH:mm:ss};;3"], lines[1..]);
        Assert.False(log.IsRunning);
    }

    [Fact]
    public void Each_start_makes_a_new_file()
    {
        using var log = new SensorLog(_folder, CultureInfo.InvariantCulture);
        for (int i = 0; i < 2; i++)
        {
            log.Start(Shown);
            log.Write(At(i, 1.5f));
            Assert.NotNull(log.Stop());
        }
        Assert.Equal(2, Directory.GetFiles(_folder).Length);
        log.Start(Shown);
        Assert.Null(log.Stop());
    }

    [Fact]
    public void Says_when_it_cannot_write_and_ends()
    {
        File.WriteAllText(_folder, "in the way");
        try
        {
            using var log = new SensorLog(_folder);
            string? reason = null;
            log.Failed += r => reason = r;
            log.Start(Shown);
            log.Write(At(0, 1));
            Assert.NotNull(reason);
            Assert.False(log.IsRunning);
        }
        finally { File.Delete(_folder); }
    }
}
