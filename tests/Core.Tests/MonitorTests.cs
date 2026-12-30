using System.Diagnostics;
using static HardwareMonitor.Core.Tests.TestData;

namespace HardwareMonitor.Core.Tests;

public class MonitorTests
{
    readonly FakeSource _source = new();
    readonly List<Snapshot> _snapshots = [];

    SensorMonitor Opened(PollMode mode = PollMode.Window, Settings? settings = null)
    {
        var monitor = new SensorMonitor(_source, settings ?? new Settings(), mode);
        monitor.SnapshotReady += _snapshots.Add;
        monitor.OpenGroups();
        return monitor;
    }

    static void Run(SensorMonitor monitor, double from, double to)
    {
        for (double s = from; s < to; s++) monitor.Tick(Start.AddSeconds(s));
    }

    [Theory]
    [InlineData(PollMode.Window, 120, 120, 60, 60)]
    [InlineData(PollMode.Tray, 24, 24, 2, 12)]
    public void Each_group_is_read_at_its_own_rate(PollMode mode, int cpu, int gpu, int storage, int board)
    {
        using SensorMonitor monitor = Opened(mode);
        Run(monitor, 0, 120);
        Assert.Equal((cpu, gpu, storage, board),
            (_source.Reads[DeviceGroup.Cpu], _source.Reads[DeviceGroup.Gpu], _source.Reads[DeviceGroup.Storage], _source.Reads[DeviceGroup.Board]));
    }

    [Fact]
    public void Opening_the_window_reads_at_once()
    {
        using SensorMonitor monitor = Opened(PollMode.Tray);
        Run(monitor, 0, 2);
        monitor.Mode = PollMode.Window;
        monitor.Tick(Start.AddSeconds(2));
        Assert.Equal(2, _source.Reads[DeviceGroup.Storage]);
    }

    [Fact]
    public void Sleep_causes_no_backlog()
    {
        using SensorMonitor monitor = Opened();
        Run(monitor, 0, 3);
        Run(monitor, 28800, 28803);
        Assert.Equal(6, _source.Reads[DeviceGroup.Cpu]);
    }

    [Fact]
    public void After_sleep_every_group_is_opened_again_before_it_is_read()
    {
        var log = new List<string>();
        Action? open = null;
        _source.OnOpen = g => log.Add($"open {g}");
        _source.OnRead = g => { log.Add($"read {g}"); return [new(Sensor($"/{g}", g), 1)]; };
        using var monitor = new SensorMonitor(_source, new Settings()) { RunOpener = o => { open = o; return Task.CompletedTask; } };
        monitor.SnapshotReady += _snapshots.Add;
        monitor.OpenGroups();
        monitor.Tick(Start);
        log.Clear();

        monitor.Reopen();
        monitor.Tick(Start.AddHours(8));
        Assert.Empty(log);
        open!();
        monitor.Tick(Start.AddHours(8).AddSeconds(1));
        Assert.Equal(6, log.Count(l => l.StartsWith("open")));
        Assert.Equal(6, log.Count(l => l.StartsWith("read")));
        Assert.All(_snapshots[^1].Groups.Values, g => Assert.Equal(GroupState.Ready, g.State));
    }

    [Fact]
    public void Setting_the_clock_back_does_not_stop_the_readings()
    {
        using SensorMonitor monitor = Opened();
        Run(monitor, 0, 3);
        Run(monitor, -3600, -3597);
        Assert.Equal(6, _source.Reads[DeviceGroup.Cpu]);
    }

    [Fact]
    public void A_group_that_cannot_be_opened_does_not_affect_the_others()
    {
        _source.OnOpen = g => { if (g == DeviceGroup.Storage) throw new InvalidOperationException("no access"); };
        using SensorMonitor monitor = Opened();
        monitor.Tick(Start);
        Assert.Equal((GroupState.Failed, "no access"), (_snapshots[^1].Groups[DeviceGroup.Storage].State, _snapshots[^1].Groups[DeviceGroup.Storage].Error));
        Assert.Equal(GroupState.Ready, _snapshots[^1].Groups[DeviceGroup.Memory].State);
        Assert.False(_source.Reads.ContainsKey(DeviceGroup.Storage));
    }

    [Fact]
    public void A_failed_read_is_reported_and_tried_again()
    {
        bool broken = true;
        _source.OnRead = g => broken && g == DeviceGroup.Gpu ? throw new InvalidOperationException("driver reset") : [new(Sensor($"/{g}", g), 1)];
        using SensorMonitor monitor = Opened();
        monitor.Tick(Start);
        Assert.Equal(GroupState.Failed, _snapshots[^1].Groups[DeviceGroup.Gpu].State);
        Assert.Equal(GroupState.Ready, _snapshots[^1].Groups[DeviceGroup.Cpu].State);
        broken = false;
        monitor.Tick(Start.AddSeconds(1));
        Assert.Equal(GroupState.Ready, _snapshots[^1].Groups[DeviceGroup.Gpu].State);
    }

    [Fact]
    public void Nothing_is_published_when_nothing_is_due()
    {
        using SensorMonitor monitor = Opened();
        monitor.Tick(Start);
        monitor.Tick(Start.AddMilliseconds(500));
        Assert.Single(_snapshots);
    }

    [Fact]
    public void Alerts_reach_the_listener_and_the_snapshot()
    {
        var events = new List<string>();
        float value = 99;
        SensorInfo sensor = Sensor("/cpu");
        _source.OnRead = g => g == DeviceGroup.Cpu ? [new(sensor, value)] : [];
        Settings settings = new();
        using SensorMonitor monitor = Opened(settings: settings with { Limits = settings.Limits.Add("/cpu", 95) });
        monitor.AlertRaised += a => events.Add($"raised {a.Value}");
        monitor.AlertCleared += a => events.Add("cleared");
        Run(monitor, 0, 15);
        Assert.Single(_snapshots[^1].Alerts);
        value = 50;
        monitor.Tick(Start.AddSeconds(15));
        Assert.Equal(["raised 99", "cleared"], events);
        Assert.Empty(_snapshots[^1].Alerts);
    }

    [Fact]
    public async Task Fast_groups_deliver_while_memory_is_still_opening()
    {
        using var release = new ManualResetEventSlim();
        _source.OnOpen = g => { if (g == DeviceGroup.Memory) release.Wait(); };
        var ready = new TaskCompletionSource<Snapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var monitor = new SensorMonitor(_source, new Settings());
        monitor.SnapshotReady += s =>
        {
            if (s.Groups[DeviceGroup.Board].State == GroupState.Ready) ready.TrySetResult(s);
            if (s.Groups[DeviceGroup.Memory].State == GroupState.Ready) complete.TrySetResult();
        };
        monitor.Start();
        Snapshot early = await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(GroupState.Opening, early.Groups[DeviceGroup.Memory].State);
        Assert.NotEmpty(early.Groups[DeviceGroup.Cpu].Readings);
        release.Set();
        await complete.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Closing_during_a_slow_open_is_quick_and_still_closes_the_sensors()
    {
        using var release = new ManualResetEventSlim();
        using var opening = new ManualResetEventSlim();
        _source.OnOpen = _ => { opening.Set(); release.Wait(); };
        var monitor = new SensorMonitor(_source, new Settings());
        monitor.Start();
        opening.Wait(TimeSpan.FromSeconds(5));
        var clock = Stopwatch.StartNew();
        monitor.Dispose();
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 4);
        Assert.False(_source.Disposed);
        release.Set();
        for (int i = 0; i < 50 && !_source.Disposed; i++) await Task.Delay(100);
        Assert.True(_source.Disposed);
    }

    [Fact]
    public async Task An_event_handler_may_dispose_the_monitor()
    {
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var monitor = new SensorMonitor(_source, new Settings());
        monitor.SnapshotReady += _ => { monitor.Dispose(); disposed.TrySetResult(); };
        monitor.Start();
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (int i = 0; i < 50 && !_source.Disposed; i++) await Task.Delay(100);
        Assert.True(_source.Disposed);
    }

    [Fact]
    public void Two_days_of_readings_stay_within_the_memory_budget()
    {
        using var monitor = new SensorMonitor(Replay(Full), new Settings());
        monitor.OpenGroups();
        long before = GC.GetTotalMemory(forceFullCollection: true);
        // One hour at full rate fills the detail, then one read a minute fills the minutes twice over.
        Run(monitor, 0, 3600);
        for (int m = 60; m < 2 * 24 * 60; m++) monitor.Tick(Start.AddMinutes(m));
        double megabytes = (GC.GetTotalMemory(forceFullCollection: true) - before) / 1048576.0;
        Assert.InRange(megabytes, 0, 12);
    }
}
