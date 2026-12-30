using System.Diagnostics;
using HardwareMonitor.Core;

namespace HardwareMonitor.Probe;

/// <summary>Opens the sensors several times in a row, as the app does after the PC has slept, and reports what each round found.</summary>
static class ReopenCheck
{
    public static void Run(int rounds, TextWriter output)
    {
        using var source = new LiveSensorSource();
        HashSet<string>? first = null;
        for (int round = 1; round <= rounds; round++)
        {
            var clock = Stopwatch.StartNew();
            foreach (DeviceGroup group in Enum.GetValues<DeviceGroup>()) source.Open(group);
            double open = clock.Elapsed.TotalSeconds;
            Thread.Sleep(1000);
            SensorReading[] all = [.. Enum.GetValues<DeviceGroup>().SelectMany(source.Read)];
            HashSet<string> withValue = [.. all.Where(r => r.Value is not null).Select(r => r.Sensor.Id)];
            first ??= withValue;
            using Process process = Process.GetCurrentProcess();
            float? cpu = all.FirstOrDefault(r => r.Sensor is { Group: DeviceGroup.Cpu, Name: "CPU Package", Type: LibreHardwareMonitor.Hardware.SensorType.Temperature }).Value;
            output.WriteLine($"round {round}: opened in {open:F1} s, {all.Length} sensors, {withValue.Count} with a value, CPU {cpu} °C, " +
                $"private memory {process.PrivateMemorySize64 / 1048576} MB, {process.HandleCount} handles");
            string[] lost = [.. first.Except(withValue)];
            if (lost.Length > 0) output.WriteLine($"  lost since round 1: {string.Join(", ", lost)}");
        }
    }
}
