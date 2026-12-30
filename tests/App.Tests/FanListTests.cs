using System.Diagnostics;
using HardwareMonitor.Core;

namespace HardwareMonitor.App.Tests;

public class FanListTests
{
    public const string Fan5 = "/lpc/nct6798d/0/control/4";

    /// <summary>The recorded board with seven connectors, of which five have a turning fan.</summary>
    internal static Snapshot WithFans(Replayed pc, FanState? special = null) => pc.Snapshot with
    {
        Fans = [.. Enumerable.Range(0, 7).Select(i => $"/lpc/nct6798d/0/control/{i}").Select(id => id == special?.Id ? special : new FanState(id, FanMode.Automatic, null, FanReason.None))]
    };

    [Fact]
    public void Lists_turning_fans_with_their_names()
    {
        var pc = new Replayed(Replayed.Full);
        var list = new FanList(pc.History, new Access(true, true));
        list.Update(WithFans(pc), new Settings { Names = new Settings().Names.Add("/lpc/nct6798d/0/fan/4", "Rear") }.SetFan(Fan5, 60));
        Assert.Equal<string>(["Fan #1", "Fan #2", "Fan #3", "Rear", "Fan #6"], list.Rows.Select(r => r.Name));
        Assert.Equal((true, 60, "100 %"), (list.Rows[3].IsFixed, list.Rows[3].Percent, list.Rows[3].Power));
        Assert.Equal((false, 100), (list.Rows[0].IsFixed, list.Rows[0].Percent));
        Assert.Equal("2 connectors have no turning fan and are not shown.", list.Note);
    }

    [Fact]
    public void Says_why_there_is_nothing_to_set()
    {
        var pc = new Replayed(Replayed.NoAdmin);
        var list = new FanList(pc.History, new Access(false, false));
        list.Update(pc.Snapshot, new Settings());
        Assert.Equal("Setting fans needs admin rights and the PawnIO driver.", list.Note);
    }

    [Fact]
    public void Every_reason_has_its_own_words()
    {
        FanReason[] reasons = [FanReason.Stopped, FanReason.Interfered, FanReason.Unprotected, FanReason.NotAnswering];
        Assert.Equal(4, reasons.Select(r => FanList.Words(new FanState(Fan5, FanMode.Failed, 50, r))).Distinct().Count());
        Assert.Contains("50 %", FanList.Words(new FanState(Fan5, FanMode.Paused, 50, FanReason.TooHot)));
    }

    [Theory]
    [InlineData(null, 100)]
    [InlineData(63f, 65)]
    [InlineData(12f, 40)]
    public void A_fixed_speed_starts_where_the_fan_is(float? power, int percent) => Assert.Equal(percent, FanList.Nearest(power));

    [Fact]
    public void The_guard_process_starts_answers_and_ends()
    {
        string app = Path.Combine(AppContext.BaseDirectory, "HardwareMonitor.exe");
        HashSet<int> before = [.. Process.GetProcessesByName("HardwareMonitor").Select(p => p.Id)];
        var guard = new ProcessFanGuard(() => new ProcessStartInfo(app, [Program.GuardFans]));
        Assert.True(guard.Hold(Fan5, new FanRegisters(0x40, 255)));
        Process process = Assert.Single(Process.GetProcessesByName("HardwareMonitor"), p => !before.Contains(p.Id));
        Assert.True(guard.Beat());
        guard.Free(Fan5);
        guard.Stop();
        Assert.True(process.WaitForExit(5000));

        Assert.True(guard.Hold(Fan5, new FanRegisters(0x40, 255)));
        Process.GetProcessesByName("HardwareMonitor").Single(p => !before.Contains(p.Id)).Kill();
        Assert.True(guard.Beat()); // It starts another one.
        guard.Free(Fan5);
        guard.Stop();
    }
}
