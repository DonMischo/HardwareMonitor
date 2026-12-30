using HardwareMonitor.Core;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.App.Tests;

public class TrayTests
{
    static TrayView Tray(Replayed pc, Settings? settings = null, int secondsLater = 0) =>
        pc.Builder.BuildTray(pc.Snapshot, settings ?? new Settings(), pc.Snapshot.Time.AddSeconds(secondsLater));

    [Fact]
    public void Shows_five_readings()
    {
        TrayView v = Tray(new Replayed(Replayed.Full, seconds: 4));
        Assert.Equal(["CPU temperature 100 °C", "CPU load 99 %", "GPU temperature 42 °C", "GPU load 37 %", "System memory 47 %"], v.Readings.Select(r => $"{r.Name} {r.Text}"));
        Assert.Equal(("100", false, "CPU has reached its limit"), (v.Temperature, v.Alert, v.Attention!.Headline));
        Assert.Equal("CPU 100 °C, 99 %\nGPU 42 °C, 37 %", v.Tooltip);
    }

    [Fact]
    public void An_alert_reaches_the_icon_and_the_tooltip()
    {
        TrayView v = Tray(new Replayed(Replayed.Full, seconds: 12));
        Assert.True(v.Alert);
        Assert.StartsWith("CPU is too hot\nCPU ", v.Tooltip);
    }

    [Fact]
    public void Is_quiet_while_all_is_fine()
    {
        var pc = new Replayed(Replayed.Full);
        Settings high = new() { Limits = new Settings().Limits.Add(pc.Find("CPU Package", SensorType.Temperature).Id, 150) };
        Assert.Null(Tray(new Replayed(Replayed.Full, 12, high), high).Attention);
    }

    [Fact]
    public void Without_admin_rights_the_icon_shows_no_temperature()
    {
        TrayView v = Tray(new Replayed(Replayed.NoAdmin));
        Assert.Null(v.Temperature);
        Assert.Equal(("–", "CPU temperature is unknown"), (v.Readings[0].Text, v.Attention!.Headline));
    }

    [Fact]
    public void Old_values_are_not_shown_as_current()
    {
        TrayView v = Tray(new Replayed(Replayed.Full, seconds: 12), secondsLater: 30);
        Assert.Equal((null, false, "The sensors have stopped answering"), (v.Temperature, v.Alert, v.Tooltip));
        Assert.All(v.Readings, r => Assert.Equal("–", r.Text));
    }

    [Fact]
    public void Pinned_sensors_come_in_the_order_they_were_pinned()
    {
        var pc = new Replayed(Replayed.Full);
        SensorInfo fan = pc.Find("Fan #2", SensorType.Fan), clock = pc.Find("CPU Core #1", SensorType.Clock);
        Settings s = new Settings().Pin(fan.Id, true).Pin("/gone", true).Pin(clock.Id, true).Rename(fan, "CPU fan");
        var pinned = pc.Builder.Build(pc.Snapshot, s, TimeSpan.FromMinutes(1), null).Pinned;
        Assert.Equal(["CPU fan", "CPU Core #1"], pinned.Select(p => p.Name));
        Assert.EndsWith(" rpm", pinned[0].Text);
        Assert.EndsWith(" MHz", pinned[1].Text);
    }

    [Fact]
    public void One_sensor_notifies_at_most_every_quarter_hour()
    {
        var pc = new Replayed(Replayed.Full);
        var cpu = new Alert(pc.Find("CPU Package", SensorType.Temperature), 99, 95, Replayed.Start);
        var gpu = cpu with { Sensor = pc.Find("GPU Core", SensorType.Temperature) };
        var gate = new NotificationGate();
        DateTimeOffset At(int minutes) => Replayed.Start.AddMinutes(minutes);
        Assert.Equal([true, false, true, true, false], [gate.Allows(cpu, At(0)), gate.Allows(cpu, At(14)), gate.Allows(gpu, At(14)), gate.Allows(cpu, At(15)), gate.Allows(cpu, At(29))]);
    }

    [Theory]
    [InlineData("7", false, 16)]
    [InlineData("95", false, 16)]
    [InlineData("100", true, 24)]
    [InlineData("!", true, 32)]
    public void Draws_the_icon(string text, bool alert, int size)
    {
        using var picture = TrayIcon.Draw(text, alert, lightTaskbar: false, size);
        var pixels = from x in Enumerable.Range(0, size) from y in Enumerable.Range(0, size) select picture.GetPixel(x, y);
        Assert.Contains(pixels, p => p is { A: > 200, R: > 230, G: > 230, B: > 230 });
        Assert.Equal(alert, pixels.Any(p => p is { A: > 200, R: > 150, G: < 80 }));
    }

    [Fact]
    public void A_second_copy_wakes_the_first_and_steps_aside()
    {
        string key = $"test {Guid.NewGuid()}";
        using var shown = new SemaphoreSlim(0);
        SingleInstance first = SingleInstance.Claim(key, () => shown.Release())!;
        Assert.NotNull(first);
        Assert.Null(SingleInstance.Claim(key, () => { }));
        Assert.True(shown.Wait(TimeSpan.FromSeconds(5)));
        Assert.Null(SingleInstance.Claim(key.ToUpperInvariant(), () => { }));
        Assert.True(shown.Wait(TimeSpan.FromSeconds(5)));
        first.Dispose();
        using SingleInstance? next = SingleInstance.Claim(key, () => { });
        Assert.NotNull(next);
    }
}
