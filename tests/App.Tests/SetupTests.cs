using System.Xml.Linq;

namespace HardwareMonitor.App.Tests;

public class SetupTests
{
    [Theory]
    [InlineData("1.9.3", "Outdated")]
    [InlineData("2.0.0", "Ready")]
    [InlineData("2.2.0", "Ready")]
    [InlineData("", "Missing")]
    public void Judges_the_driver_by_its_version(string version, string state) => Assert.Equal(state, Driver.Judge(version).ToString());

    [Fact]
    public void Nothing_is_offered_when_nothing_is_missing()
    {
        var pc = new Replayed(Replayed.Full);
        Assert.Equal(Offer.None, pc.Builder.Build(pc.Snapshot, new Core.Settings(), TimeSpan.FromMinutes(1), null).Status.Offer);
    }

    [Theory]
    [InlineData(@"C:\Program Files\HardwareMonitor\HardwareMonitor.exe", true)]
    [InlineData(@"c:\program files\hardwaremonitor\hardwaremonitor.exe", true)]
    [InlineData(@"C:\Program Files Fake\HardwareMonitor.exe", false)]
    [InlineData(@"C:\Program Files\..\Users\x\HardwareMonitor.exe", false)]
    [InlineData(@"D:\GitHub\HardwareMonitor\HardwareMonitor.exe", false)]
    public void Starts_with_Windows_only_from_a_protected_folder(string app, bool allowed) => Assert.Equal(allowed, Autostart.IsProtected(app, @"C:\Program Files"));

    [Fact]
    public void The_task_runs_without_an_end_in_the_tray_and_as_admin()
    {
        XElement task = XElement.Parse(Autostart.Definition(@"C:\Program Files\A & B\app.exe", "S-1-5-21-1"));
        string Value(string name) => task.Descendants().First(e => e.Name.LocalName == name).Value;
        Assert.Equal((@"C:\Program Files\A & B\app.exe", "--tray", "PT0S", "HighestAvailable", "false"),
            (Value("Command"), Value("Arguments"), Value("ExecutionTimeLimit"), Value("RunLevel"), Value("DisallowStartIfOnBatteries")));
    }

    [Fact]
    public void This_test_program_may_not_start_with_Windows() => Assert.False(Autostart.CanTurnOn || Autostart.Apply(true));
}
