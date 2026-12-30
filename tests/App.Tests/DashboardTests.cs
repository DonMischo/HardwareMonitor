using System.Collections.Immutable;
using HardwareMonitor.Core;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.App.Tests;

public class DashboardTests
{
    const string NoAdmin = "1-no-admin-no-driver", NoDriver = "2-admin-no-driver", Full = "3-admin-with-driver";
    static readonly TimeSpan TenMinutes = TimeSpan.FromMinutes(10);
    static readonly DateTimeOffset Start = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    static DashboardView Build(string recording, int seconds = 3, Settings? settings = null, TimeSpan? cursor = null, bool? driver = null)
    {
        var pc = new Replayed(recording, seconds, settings, driver);
        return pc.Builder.Build(pc.Snapshot, settings ?? new Settings(), TenMinutes, cursor);
    }

    static Settings WithLimit(string id, float limit) => new() { Limits = ImmutableDictionary<string, float>.Empty.Add(id, limit) };

    static string PackageId()
    {
        var source = new ReplaySensorSource(Recording.Load(Path.Combine(AppContext.BaseDirectory, "fixtures", $"{Full}.json")));
        return source.Read(DeviceGroup.Cpu).First(r => r.Sensor.Name == "CPU Package" && r.Sensor.Type == SensorType.Temperature).Sensor.Id;
    }

    [Fact]
    public void Shows_the_values_of_the_recording()
    {
        DashboardView v = Build(Full, seconds: 4);
        Assert.Equal(("Core i9-9900K", "100", "99", "132"), (v.Cpu.Model, v.Cpu.Temperature.Reading, v.Cpu.Load.Reading, v.Cpu.Power.Reading));
        Assert.Equal(("GeForce RTX 4090", "42", "37", "45"), (v.Gpu.Model, v.Gpu.Temperature.Reading, v.Gpu.Load.Reading, v.Gpu.Power.Reading));
        Assert.Equal(["System memory: 29.9 of 64 GB", "Graphics memory: 2.7 of 24 GB"], v.Memory.Select(m => $"{m.Name}: {m.Text}"));
        Assert.Equal(0.467, v.Memory[0].Fraction, 0.001);
        Assert.Equal(
        [
            new DriveView("Samsung SSD 980 PRO 1TB", "42 °C", "1.3 MB/s", "2.3 MB/s"),
            new DriveView("Samsung SSD 870 EVO 4TB", "34 °C", "26 KB/s", "136 KB/s")
        ], v.Drives);
        Assert.Equal(["Fan #1", "Fan #2", "Fan #3", "Fan #5", "Fan #6", "GPU fans"], v.Fans.Select(f => f.Name));
        Assert.Equal(new ValueView("GPU fans", "Stopped"), v.Fans[^1]);
        Assert.Equal(["Download", "Upload"], v.Network.Select(n => n.Name));
        Assert.All([v.DrivesNote, v.FansNote, v.NetworkNote, v.MemoryNote], Assert.Null);
    }

    [Fact]
    public void Says_so_when_the_cpu_is_too_hot()
    {
        StatusView early = Build(Full).Status, late = Build(Full, seconds: 12).Status;
        Assert.Equal((StatusLevel.Close, "CPU has reached its limit"), (early.Level, early.Headline));
        Assert.Equal((StatusLevel.TooHot, "CPU is too hot"), (late.Level, late.Headline));
        Assert.Equal("100 °C, with the limit set to 95 °C. Check the CPU cooler and the airflow.", late.Detail);
    }

    [Theory]
    [InlineData(104, nameof(StatusLevel.Close), "CPU is close to its limit")]
    [InlineData(150, nameof(StatusLevel.Good), "Everything is running within limits")]
    public void The_headline_follows_the_headroom(float limit, string level, string headline)
    {
        StatusView s = Build(Full, seconds: 12, WithLimit(PackageId(), limit)).Status;
        Assert.Equal((level, headline), (s.Level.ToString(), s.Headline));
        if (level == nameof(StatusLevel.Good)) Assert.Equal("Samsung SSD 870 EVO 4TB is closest, with 36 °C to spare.", s.Detail);
    }

    [Theory]
    [InlineData(NoAdmin, false, "needs admin rights and the PawnIO driver", "Driver")]
    [InlineData(NoAdmin, true, "needs admin rights", "Admin")]
    [InlineData(NoDriver, false, "needs the PawnIO driver", "Driver")]
    public void Never_claims_all_is_fine_without_the_cpu_temperature(string recording, bool driver, string reason, string offer)
    {
        DashboardView v = Build(recording, driver: driver);
        Assert.Equal((StatusLevel.Waiting, "CPU temperature is unknown", offer), (v.Status.Level, v.Status.Headline, v.Status.Offer.ToString()));
        Assert.StartsWith($"It {reason}. Of the rest, ", v.Status.Detail);
        Assert.Equal($"N{reason[1..]}", v.Cpu.Temperature.Chart.Note);
        Assert.Equal(("–", "–"), (v.Cpu.Temperature.Reading, v.Cpu.Power.Reading));
        Assert.Null(v.Cpu.Load.Chart.Note);
        Assert.Equal($"CPU and case fans: {reason}", v.FansNote);
    }

    [Fact]
    public void Drives_explain_why_they_are_missing() => Assert.Equal("Needs admin rights", Build(NoAdmin).DrivesNote);

    [Fact]
    public void Everything_is_loading_at_the_start()
    {
        var groups = Enum.GetValues<DeviceGroup>().ToImmutableDictionary(g => g, _ => GroupSnapshot.Opening);
        DashboardView v = new DashboardBuilder(new SensorHistory(), new Access(true, true)).Build(new Snapshot(Start, groups, []), new Settings(), TenMinutes, null);
        Assert.Equal("Reading the sensors", v.Status.Headline);
        Assert.Equal(["Loading…", "Loading…", "Loading…", "Loading…"], [v.Cpu.Temperature.Chart.Note!, v.DrivesNote!, v.FansNote!, v.NetworkNote!]);
        Assert.Equal("Reading the memory modules…", v.MemoryNote);
    }

    [Fact]
    public void The_cursor_shows_the_same_moment_in_every_chart()
    {
        DashboardView v = Build(Full, seconds: 4, cursor: TimeSpan.FromSeconds(3));
        MetricView[] all = [v.Cpu.Temperature, v.Cpu.Load, v.Cpu.Power, v.Gpu.Temperature, v.Gpu.Load, v.Gpu.Power];
        Assert.All(all, m => Assert.Equal(Start, m.Chart.Marked!.Value.Time));
        Assert.Equal(["99", "100", "135", "42", "27", "33"], all.Select(m => m.Reading));
    }

    [Fact]
    public void A_moment_without_readings_has_no_value() =>
        Assert.Equal("–", Build(Full, cursor: TimeSpan.FromMinutes(5)).Cpu.Load.Reading);

    [Fact]
    public void Names_and_hidden_sensors_are_respected()
    {
        Settings s = new();
        s = s with
        {
            Names = s.Names.Add("/lpc/nct6798d/0/fan/1", "Front"),
            Hidden = s.Hidden.Add("/lpc/nct6798d/0/fan/0", true).Add("/lpc/nct6798d/0/fan/3", false)
        };
        Assert.Equal(["Front", "Fan #3", "Fan #4", "Fan #5", "Fan #6", "GPU fans"], Build(Full, settings: s).Fans.Select(f => f.Name));
    }
}
