using System.Diagnostics;
using HardwareMonitor.Core;

namespace HardwareMonitor.Probe;

/// <summary>
/// Runs the app's own fan control on the real board: set a fan, end normally, crash, and crash together with the guard.
/// Each time the chip has to show the board's own mode again. Only one fan is set, to 80 %.
/// </summary>
static class FanControlCheck
{
    const int Percent = 80;

    public static bool Run(int fan, string app, string journal, TextWriter output)
    {
        string id = $"/lpc/nct6798d/0/control/{fan - 1}";
        using var source = new LiveSensorSource();
        source.Open(DeviceGroup.Board);
        IFanChip chip = source;
        if (chip.Read(id) is not { } before) { output.WriteLine("This fan cannot be read."); return false; }
        output.WriteLine($"before: {Show(before)}");
        if (before.IsFixed) { output.WriteLine("The fan is not on automatic. Nothing was changed."); return false; }
        bool good = true;
        try
        {
            good &= Round("normal end", (child, _) => { child.StandardInput.WriteLine(); child.WaitForExit(10000); }, false);
            good &= Round("crash", (child, _) => child.Kill(), false);
            good &= Round("crash together with the guard", (child, guards) => { foreach (Process g in guards) g.Kill(); child.Kill(); }, true);
        }
        finally
        {
            // Whatever happened above, the fan must not stay fixed.
            for (int i = 0; i < 20 && chip.Read(id) is not { IsFixed: false }; i++)
            {
                output.WriteLine("The check itself gives the fan back.");
                if (!chip.Write(id, before)) Thread.Sleep(500);
            }
            File.Delete(journal);
        }
        output.WriteLine($"after: {(chip.Read(id) is { } r ? Show(r) : "unreadable")}");
        return good;

        bool Round(string name, Action<Process, Process[]> end, bool needsNextStart)
        {
            HashSet<int> known = [.. Process.GetProcessesByName("HardwareMonitor").Select(p => p.Id)];
            using Process child = Child();
            string? said = child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(40)).GetAwaiter().GetResult();
            FanRegisters? during = chip.Read(id);
            Process[] guards = [.. Process.GetProcessesByName("HardwareMonitor").Where(p => !known.Contains(p.Id))];
            bool set = during is { } d && FanRegisters.Fixed(Percent).Matches(d);
            output.WriteLine($"{name}: app says {said}, chip {(during is { } x ? Show(x) : "unreadable")}, guards {guards.Length} with {guards.Sum(g => g.PrivateMemorySize64) / 1048576} MB");
            Thread.Sleep(5000);
            output.WriteLine($"  speed after 5 s: {Speed()} rpm");
            var clock = Stopwatch.StartNew();
            end(child, guards);
            if (needsNextStart)
            {
                Thread.Sleep(3000);
                output.WriteLine($"  both gone, chip {(chip.Read(id) is { } alone ? Show(alone) : "unreadable")}, so the next start has to help");
                using Process next = Child("look");
                next.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(40)).GetAwaiter().GetResult();
                next.StandardInput.WriteLine();
                next.WaitForExit(10000);
            }
            bool back = SpinWait.SpinUntil(() => { Thread.Sleep(50); return chip.Read(id) is { } r && before.Matches(r); }, TimeSpan.FromSeconds(20));
            output.WriteLine($"  given back: {(back ? $"yes, after {clock.Elapsed.TotalSeconds:F1} s" : "NO")}");
            bool ended = SpinWait.SpinUntil(() => guards.All(g => g.HasExited), TimeSpan.FromSeconds(10));
            output.WriteLine($"  guard ended: {(ended ? "yes" : "NO")}, note on disk left: {(File.Exists(journal) ? "yes" : "no")}");
            Thread.Sleep(3000);
            return set && back && ended;
        }

        string Speed() => source.Read(DeviceGroup.Board).FirstOrDefault(r => r.Sensor.Id == FanControl.SpeedSensorOf(id)).Value?.ToString("F0") ?? "-";

        Process Child(string what = "set") => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["--fan-child", id, app, journal, what])
            { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true })!;
    }

    static string Show(FanRegisters r) => $"mode {r.Mode:X2} value {r.Value}";

    /// <summary>Stands in for the app, so that it can be ended in every way.</summary>
    public static void Child(string fan, string app, string journal, bool set)
    {
        var source = new LiveSensorSource();
        var guard = new ProcessFanGuard(() => new ProcessStartInfo(app, ["--fan-guard"]));
        Settings settings = set ? new Settings().SetFan(fan, Percent) : new Settings();
        using var monitor = new SensorMonitor(source, settings, fans: new FanControl(source, guard, new FanJournal(journal)));
        bool told = false;
        var clock = Stopwatch.StartNew();
        monitor.SnapshotReady += s =>
        {
            FanState? state = s.Fans.FirstOrDefault(f => f.Id == fan);
            if (told || state is null || set && state.Mode != FanMode.Fixed && clock.Elapsed < TimeSpan.FromSeconds(30)) return;
            told = true;
            Console.WriteLine($"{state.Mode} {state.Reason} after {clock.Elapsed.TotalSeconds:F1} s");
        };
        monitor.Start();
        Console.ReadLine();
    }
}
