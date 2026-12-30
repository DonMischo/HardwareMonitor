using static HardwareMonitor.Core.Tests.TestData;

namespace HardwareMonitor.Core.Tests;

public class HistoryTests
{
    readonly SensorHistory _history = new();
    readonly SensorInfo _sensor = Sensor();

    void Add(double second, float? value) => _history.Add(DeviceGroup.Cpu, Start.AddSeconds(second), [new(_sensor, value)]);

    [Fact]
    public void Keeps_one_hour_in_detail()
    {
        for (int s = 0; s < 4000; s++) Add(s, s);
        var points = _history.Recent(_sensor, Start);
        Assert.Equal(3600, points.Count);
        Assert.Equal(new HistoryPoint(Start.AddSeconds(400), 400), points[0]);
        Assert.Equal(new HistoryPoint(Start.AddSeconds(3999), 3999), points[^1]);
        Assert.Equal(60, _history.Recent(_sensor, Start.AddSeconds(3940)).Count);
    }

    [Fact]
    public void Sums_up_each_finished_minute()
    {
        Add(0, 10); Add(20, 20); Add(40, 60);
        Assert.Empty(_history.PerMinute(_sensor, Start));
        Add(60, 5);
        Assert.Equal([new MinuteStat(Start, 10, 30, 60)], _history.PerMinute(_sensor, Start));
    }

    [Fact]
    public void The_average_counts_time_and_not_readings()
    {
        Assert.Null(_history.Average(_sensor, Start));
        Add(0, 20);
        Assert.Equal(20, _history.Average(_sensor, Start));
        Add(60, 20); // One minute at the slow rate, then one at the fast rate.
        for (int s = 61; s <= 120; s++) Add(s, 80);
        Assert.Equal(50, _history.Average(_sensor, Start)!.Value, 0.5f);
        Assert.Equal(80, _history.Average(_sensor, Start.AddSeconds(61)));
    }

    [Fact]
    public void The_average_leaves_out_sleep_and_missing_values()
    {
        Add(0, 20); Add(1, 20); Add(2, null); Add(3, 20);
        Add(3000, 60); Add(3003, 60);
        Assert.Equal(40, _history.Average(_sensor, Start));
    }

    [Fact]
    public void Keeps_24_hours_of_minutes()
    {
        for (int m = 0; m <= 1500; m++) Add(m * 60, m);
        var minutes = _history.PerMinute(_sensor, Start);
        Assert.Equal(1440, minutes.Count);
        Assert.Equal(1499, minutes[^1].Average);
    }

    [Fact]
    public void Missing_values_leave_a_gap_instead_of_a_zero()
    {
        Add(0, 1); Add(1, null); Add(2, 3);
        Assert.Equal([1f, 3f], _history.Recent(_sensor, Start).Select(p => p.Value));
        Assert.Equal((1f, 3f), _history.Extremes(_sensor));
    }

    [Fact]
    public void Old_values_do_not_reappear_when_the_ring_wraps()
    {
        Add(0, 42);
        for (int s = 1; s <= 3600; s++) Add(s, null);
        Assert.Empty(_history.Recent(_sensor, Start));
    }

    [Fact]
    public void A_sensor_that_appears_later_has_no_earlier_values()
    {
        Add(0, 1);
        SensorInfo late = Sensor("/late");
        _history.Add(DeviceGroup.Cpu, Start.AddSeconds(1), [new(_sensor, 2), new(late, 7)]);
        Assert.Equal([new HistoryPoint(Start.AddSeconds(1), 7)], _history.Recent(late, Start));
        Assert.Equal(2, _history.Recent(_sensor, Start).Count);
    }

    [Fact]
    public void Fixed_values_and_unknown_sensors_have_no_history()
    {
        SensorInfo capacity = Sensor("/capacity", role: SensorRole.Fixed);
        _history.Add(DeviceGroup.Cpu, Start, [new(capacity, 16)]);
        Assert.Empty(_history.Recent(capacity, Start));
        Assert.Null(_history.Extremes(capacity));
        Assert.Empty(_history.PerMinute(Sensor(group: DeviceGroup.Gpu), Start));
    }
}
