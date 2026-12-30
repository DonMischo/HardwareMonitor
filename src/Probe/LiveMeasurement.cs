using System.Diagnostics;
using HardwareMonitor.Core;

namespace HardwareMonitor.Probe;

/// <summary>Runs the real monitor on this PC and reports what it costs, first at the window's rate, then at the tray's.</summary>
static class LiveMeasurement
{
    public static void Run(int seconds, TextWriter output)
    {
        using Process process = Process.GetCurrentProcess();
        var clock = Stopwatch.StartNew();
        var states = new Dictionary<DeviceGroup, GroupState>();
        using var allOpen = new ManualResetEventSlim();
        Snapshot? last = null;
        int snapshots = 0;

        using var monitor = new SensorMonitor(new LiveSensorSource(), new Settings());
        monitor.SnapshotReady += s =>
        {
            last = s;
            Interlocked.Increment(ref snapshots);
            foreach ((DeviceGroup group, GroupSnapshot g) in s.Groups)
            {
                if (states.GetValueOrDefault(group) == g.State) continue;
                states[group] = g.State;
                output.WriteLine($"{clock.Elapsed.TotalSeconds,6:F1} s  {group,-8} {g.State}, {g.Readings.Count} sensors {g.Error}");
            }
            if (s.Groups.Values.All(g => g.State != GroupState.Opening)) allOpen.Set();
        };
        monitor.AlertRaised += a => output.WriteLine($"{clock.Elapsed.TotalSeconds,6:F1} s  ALERT {a.Sensor.Device} {a.Sensor.Name}: {a.Value} (limit {a.Limit})");
        monitor.Start();
        if (!allOpen.Wait(TimeSpan.FromSeconds(60))) output.WriteLine("Not every group opened within 60 s.");

        foreach (PollMode mode in Enum.GetValues<PollMode>())
        {
            monitor.Mode = mode;
            Thread.Sleep(1500); // Leave out the start and the reads caused by switching.
            process.Refresh();
            TimeSpan cpu = process.TotalProcessorTime;
            long memory = process.PrivateMemorySize64;
            int count = snapshots;
            clock.Restart();
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
            process.Refresh();
            double wall = clock.Elapsed.TotalSeconds;
            double busy = (process.TotalProcessorTime - cpu).TotalSeconds;
            output.WriteLine(
                $"{mode,-6} {wall:F0} s: CPU {busy / wall / Environment.ProcessorCount * 100:F2} % of the PC ({busy / wall * 1000:F0} ms per second), " +
                $"{snapshots - count} snapshots, private memory {memory / 1048576} -> {process.PrivateMemorySize64 / 1048576} MB");
        }

        string[] ids = [.. last!.Groups.Values.SelectMany(g => g.Readings).Select(r => r.Sensor.Id)];
        output.WriteLine($"{ids.Length} sensors, {ids.Distinct().Count()} different ids");
        foreach (SensorReading s in last.Groups[DeviceGroup.Gpu].Readings.Where(r => r.Sensor.Name is "GPU Bus" or "GPU Memory"))
            output.WriteLine($"{s.Sensor.Id}: {s.Value}");
        foreach (LimitCheck c in last.Groups.Values.SelectMany(g => g.Limits))
            output.WriteLine($"limit  {c.Sensor.Device}, {c.Sensor.Name}: {c.Value} of {c.Limit} ({c.Headroom} to spare)");
        foreach (string adapter in last.Groups[DeviceGroup.Network].Readings.Select(r => r.Sensor.Device).Distinct())
            output.WriteLine($"network adapter: {adapter}");
    }
}
