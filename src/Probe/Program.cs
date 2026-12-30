using System.Diagnostics;
using System.Security.Principal;
using HardwareMonitor.Core;
using HardwareMonitor.Probe;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;

// Usage: Probe [--out file.json] [--samples 5]
// Lists every sensor the library finds, with the time each device takes to read.
// Usage: Probe --startup
// Shows how long each device group takes to open and to read.

// Usage: Probe --measure 40
// Runs the real monitor for that many seconds at each polling rate and shows what it costs.

// Usage: Probe --reopen 3
// Opens the sensors that many times in a row, as the app does after sleep, and reports whether any were lost.

// Usage: Probe --fan 5 result.txt
// Sets that board fan to another speed for 10 seconds, gives it back to the board and checks that. Needs admin rights.

if (args is ["--fan", var fan, var resultFile])
{
    using var report = new StreamWriter(resultFile) { AutoFlush = true };
    try { Environment.ExitCode = FanTest.Run(int.Parse(fan), report) ? 0 : 1; }
    catch (Exception e) { report.WriteLine(e); Environment.ExitCode = 2; }
    return;
}
// Usage: Probe --fan-control 5 HardwareMonitor.exe result.txt
// Tries the app's fan control on that board fan: normal end, crash, and crash together with the guard. Needs admin rights.

if (args is ["--fan-child", var childFan, var childApp, var childJournal, var what])
{
    FanControlCheck.Child(childFan, childApp, childJournal, what == "set");
    return;
}
if (args is ["--fan-control", var controlled, var app, var checkFile])
{
    using var report = new StreamWriter(checkFile) { AutoFlush = true };
    try { Environment.ExitCode = FanControlCheck.Run(int.Parse(controlled), app, Path.GetFullPath(checkFile) + ".journal", report) ? 0 : 1; }
    catch (Exception e) { report.WriteLine(e); Environment.ExitCode = 2; }
    return;
}
if (args is ["--reopen", var rounds])
{
    ReopenCheck.Run(int.Parse(rounds), Console.Out);
    return;
}
if (args is ["--measure", var seconds])
{
    LiveMeasurement.Run(int.Parse(seconds), Console.Out);
    return;
}
if (args is ["--startup"])
{
    StartupProfile.Run(Console.Out);
    return;
}

string? outFile = null;
int samples = 5;
for (int i = 0; i + 1 < args.Length; i += 2)
{
    if (args[i] == "--out") outFile = Path.GetFullPath(args[i + 1]);
    else if (args[i] == "--samples") samples = Math.Max(1, int.Parse(args[i + 1]));
}

bool elevated;
using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
    elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);

var computer = new Computer
{
    IsCpuEnabled = true,
    IsGpuEnabled = true,
    IsMemoryEnabled = true,
    IsMotherboardEnabled = true,
    IsControllerEnabled = true,
    IsNetworkEnabled = true,
    IsStorageEnabled = true,
    IsPsuEnabled = true
};

var clock = Stopwatch.StartNew();
computer.Open();
double openMs = clock.Elapsed.TotalMilliseconds;

var devices = new List<(IHardware Hardware, string? Parent)>();
void Collect(IHardware hardware, string? parent)
{
    devices.Add((hardware, parent));
    foreach (IHardware sub in hardware.SubHardware) Collect(sub, hardware.Name);
}
foreach (IHardware hardware in computer.Hardware) Collect(hardware, null);

var readMs = devices.ToDictionary(d => d.Hardware, _ => new List<double>());
var values = new Dictionary<ISensor, List<float?>>();
TimeSpan cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
for (int n = 0; n < samples; n++)
{
    if (n > 0) Thread.Sleep(1000);
    foreach ((IHardware hardware, _) in devices)
    {
        clock.Restart();
        hardware.Update();
        readMs[hardware].Add(Math.Round(clock.Elapsed.TotalMilliseconds, 2));
        foreach (ISensor sensor in hardware.Sensors)
        {
            if (!values.TryGetValue(sensor, out List<float?>? list)) values[sensor] = list = [];
            // JSON has no NaN or infinity; the library uses them for "no reading".
            list.Add(sensor.Value is { } v && float.IsFinite(v) ? v : null);
        }
    }
}

// CPU time stays meaningful when the PC is busy, unlike the wall-clock read times.
double cpuMs = Math.Round((Process.GetCurrentProcess().TotalProcessorTime - cpuBefore).TotalMilliseconds / samples, 1);

var result = new Recording(
    DateTimeOffset.Now, elevated, PawnIo.Version?.ToString(), Math.Round(openMs), cpuMs,
    [.. devices.Select(d => new RecordedDevice(
        d.Hardware.HardwareType.ToString(), d.Hardware.Name, d.Parent, readMs[d.Hardware],
        [.. d.Hardware.Sensors
            .OrderBy(s => s.SensorType).ThenBy(s => s.Index)
            .Select(s => new RecordedSensor(s.SensorType.ToString(), s.Name, s.Identifier.ToString(),
                values.GetValueOrDefault(s) ?? []))]))]);

computer.Close();

if (outFile is not null)
{
    Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
    result.Save(outFile);
}

Console.WriteLine($"Admin: {elevated}   PawnIO: {result.PawnIoVersion ?? "not installed"}   Open: {openMs:F0} ms   CPU time per full read: {cpuMs} ms");
foreach (RecordedDevice d in result.Devices)
{
    Console.WriteLine($"\n[{d.Type}] {d.Name}   read avg {d.ReadMs.Average():F1} ms, max {d.ReadMs.Max():F1} ms");
    foreach (RecordedSensor r in d.Sensors)
        Console.WriteLine($"  {r.Type,-12} {r.Name,-32} {(r.Values.LastOrDefault() is { } v ? v.ToString("0.##") : "-")}");
}
