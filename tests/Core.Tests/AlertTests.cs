using static HardwareMonitor.Core.Tests.TestData;

namespace HardwareMonitor.Core.Tests;

public class AlertTests
{
    readonly AlertEngine _engine = new();

    (int Raised, int Cleared) At(double second, float? value, float limit = 95)
    {
        var (raised, cleared) = _engine.Update(DeviceGroup.Cpu, Start.AddSeconds(second), [new LimitCheck(Sensor(), value, limit)]);
        return (raised.Count, cleared.Count);
    }

    [Fact]
    public void Fires_once_after_ten_seconds_over_the_limit()
    {
        for (int s = 0; s < 10; s++) Assert.Equal((0, 0), At(s, 97));
        Assert.Equal((1, 0), At(10, 98));
        Assert.Equal((0, 0), At(11, 99));
        Alert alert = Assert.Single(_engine.Active);
        Assert.Equal((99f, Start), (alert.Value, alert.Since));
    }

    [Fact]
    public void Short_spikes_do_not_fire()
    {
        for (int s = 0; s < 60; s++) Assert.Equal((0, 0), At(s, s % 9 == 0 ? 90 : 99));
    }

    [Fact]
    public void Clears_only_when_clearly_below_the_limit()
    {
        At(0, 96); At(10, 96);
        Assert.Equal((0, 0), At(11, 91));
        Assert.Equal((0, 1), At(12, 90));
        Assert.Empty(_engine.Active);
    }

    [Fact]
    public void A_missing_value_neither_starts_nor_ends_an_alert()
    {
        Assert.Equal((0, 0), At(0, null));
        At(1, 96); At(11, 96);
        Assert.Equal((0, 0), At(12, null));
        Assert.Single(_engine.Active);
    }

    [Fact]
    public void Time_asleep_does_not_count()
    {
        At(0, 96);
        Assert.Equal((0, 0), At(3600, 96));
        Assert.Equal((1, 0), At(3610, 96));
    }

    [Fact]
    public void Works_at_the_slowest_polling_rate()
    {
        At(0, 96);
        Assert.Equal((1, 0), At(60, 96));
    }

    [Fact]
    public void An_unplugged_device_loses_its_alert_and_other_groups_keep_theirs()
    {
        At(0, 96); At(10, 96);
        Assert.Empty(_engine.Update(DeviceGroup.Storage, Start.AddSeconds(11), []).Cleared);
        Assert.Single(_engine.Update(DeviceGroup.Cpu, Start.AddSeconds(12), []).Cleared);
    }

    [Fact]
    public void Raising_the_limit_clears_the_alert()
    {
        At(0, 96); At(10, 96);
        Assert.Equal((0, 1), At(11, 96, limit: 110));
    }
}
