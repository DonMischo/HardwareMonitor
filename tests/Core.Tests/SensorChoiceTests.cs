using HardwareMonitor.Core;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.Core.Tests;

public class SensorChoiceTests
{
    static readonly SensorInfo Fan = new("/fan/1", "Fan #2", SensorType.Fan, DeviceGroup.Board, "Board", SensorRole.Live);
    static readonly SensorInfo Constant = new("/ram/size", "Capacity", SensorType.Data, DeviceGroup.Memory, "Stick", SensorRole.Fixed);

    [Fact]
    public void A_name_is_trimmed_and_can_be_taken_back()
    {
        Settings named = new Settings().Rename(Fan, "  CPU fan ");
        Assert.Equal("CPU fan", named.NameOf(Fan));
        Assert.Equal("Fan #2", named.Rename(Fan, " ").NameOf(Fan));
        Assert.Empty(named.Rename(Fan, "Fan #2").Names);
    }

    [Fact]
    public void Hiding_unpins_and_pinning_shows()
    {
        Settings pinned = new Settings().Pin(Fan.Id, true);
        Settings hidden = pinned.Hide(Fan.Id, true);
        Assert.True(hidden.IsHidden(Fan, 900));
        Assert.Empty(hidden.Pinned);
        Settings again = hidden.Pin(Fan.Id, true);
        Assert.False(again.IsHidden(Fan, 900));
        Assert.False(again.Pin(Fan.Id, false).IsHidden(Fan, 900));
    }

    [Fact]
    public void Pinning_twice_pins_once() => Assert.Single(new Settings().Pin(Fan.Id, true).Pin(Fan.Id, true).Pinned);

    [Fact]
    public void Untouched_sensors_follow_the_default()
    {
        var s = new Settings();
        Assert.True(s.IsHidden(Fan, 0));
        Assert.False(s.IsHidden(Fan, 900));
        Assert.True(s.IsHidden(Constant, null));
        Assert.False(s.Rename(Fan, "Pump").IsHidden(Fan, 0));
        Assert.False(s.Hide(Constant.Id, false).IsHidden(Constant, null));
        Assert.False(s.Pin(Constant.Id, true).IsHidden(Constant, null));
    }

    [Fact]
    public void An_older_settings_file_keeps_notifications_on()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{ "Theme": "Dark" }""");
            Settings s = new SettingsStore(path).Load();
            Assert.Equal((Theme.Dark, true, true, false), (s.Theme, s.Notifications, s.TemperatureInTray, s.TrayExplained));
            new SettingsStore(path).Save((s with { Notifications = false, TrayExplained = true }).Collapse("Cpu/i9/Clock", true));
            s = new SettingsStore(path).Load();
            Assert.Equal((false, true, true), (s.Notifications, s.TemperatureInTray, s.TrayExplained));
            Assert.Equal("Cpu/i9/Clock", Assert.Single(s.Collapsed));
        }
        finally { File.Delete(path); }
    }
}
