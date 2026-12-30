using System.Diagnostics;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.Probe;

/// <summary>Opens one device group at a time and reports what each costs to open and to read.</summary>
static class StartupProfile
{
    const int Reads = 10;

    static readonly (string Name, Action<Computer> Enable)[] Groups =
    [
        ("Motherboard", c => c.IsMotherboardEnabled = true),
        ("Cpu", c => c.IsCpuEnabled = true),
        ("Gpu", c => c.IsGpuEnabled = true),
        ("Storage", c => c.IsStorageEnabled = true),
        ("Network", c => c.IsNetworkEnabled = true),
        ("Memory", c => c.IsMemoryEnabled = true),
        ("Controller", c => c.IsControllerEnabled = true),
        ("Psu", c => c.IsPsuEnabled = true)
    ];

    public static void Run(TextWriter output)
    {
        var computer = new Computer();
        var clock = Stopwatch.StartNew();
        computer.Open();
        output.WriteLine($"{"Base",-12} open {clock.Elapsed.TotalMilliseconds,7:F0} ms");

        using Process process = Process.GetCurrentProcess();
        foreach ((string name, Action<Computer> enable) in Groups)
        {
            var known = computer.Hardware.ToHashSet();
            clock.Restart();
            enable(computer);
            double openMs = clock.Elapsed.TotalMilliseconds;
            IHardware[] added = [.. computer.Hardware.Where(h => !known.Contains(h))];

            Update(added); // The first read includes one-off setup.
            process.Refresh();
            TimeSpan cpu = process.TotalProcessorTime;
            clock.Restart();
            for (int i = 0; i < Reads; i++) Update(added);
            double wallMs = clock.Elapsed.TotalMilliseconds / Reads;
            process.Refresh();
            double cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds / Reads;

            output.WriteLine($"{name,-12} open {openMs,7:F0} ms   read {wallMs,6:F1} ms wall, {cpuMs,6:F1} ms CPU   {added.Length} devices");
        }
        computer.Close();
    }

    static void Update(IEnumerable<IHardware> hardware)
    {
        foreach (IHardware h in hardware)
        {
            h.Update();
            Update(h.SubHardware);
        }
    }
}
