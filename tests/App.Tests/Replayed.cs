using System.Collections.Immutable;
using HardwareMonitor.Core;

namespace HardwareMonitor.App.Tests;

/// <summary>Plays some seconds of a recording and keeps what the app would know afterwards.</summary>
sealed class Replayed
{
    public const string NoAdmin = "1-no-admin-no-driver", NoDriver = "2-admin-no-driver", Full = "3-admin-with-driver";
    public static readonly DateTimeOffset Start = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    public SensorHistory History { get; } = new();
    public Snapshot Snapshot { get; }
    public DashboardBuilder Builder { get; }

    public Replayed(string recording, int seconds = 3, Settings? settings = null, bool? driver = null)
    {
        Recording r = Recording.Load(Path.Combine(AppContext.BaseDirectory, "fixtures", $"{recording}.json"));
        var source = new ReplaySensorSource(r);
        var alerts = new AlertEngine();
        var groups = ImmutableDictionary<DeviceGroup, GroupSnapshot>.Empty;
        DateTimeOffset now = Start;
        for (int s = 0; s < seconds; s++)
        {
            now = Start.AddSeconds(s);
            foreach (DeviceGroup g in Enum.GetValues<DeviceGroup>())
            {
                var readings = source.Read(g);
                var limits = Limits.Check(readings, (settings ?? new Settings()).Limits);
                groups = groups.SetItem(g, new GroupSnapshot(GroupState.Ready, now, readings, limits, null));
                History.Add(g, now, readings);
                alerts.Update(g, now, limits);
            }
        }
        Snapshot = new Snapshot(now, groups, alerts.Active);
        Builder = new DashboardBuilder(History, new Access(r.Elevated, driver ?? r.PawnIoVersion is not null));
    }

    public SensorInfo Find(string name, LibreHardwareMonitor.Hardware.SensorType type) =>
        Snapshot.Groups.Values.SelectMany(g => g.Readings).First(r => r.Sensor.Name == name && r.Sensor.Type == type).Sensor;
}
