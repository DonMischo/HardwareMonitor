using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace HardwareMonitor.Core;

/// <summary>
/// Starts a second process that knows how the board had its fans. It gives them back when this process ends without doing so,
/// or when it has been silent for a minute. The guard only runs while a fan is set.
/// </summary>
public sealed class ProcessFanGuard(Func<ProcessStartInfo> command) : IFanGuard
{
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    readonly Dictionary<string, FanRegisters> _holds = [];
    Process? _process;

    public bool Hold(string fan, FanRegisters original)
    {
        _holds[fan] = original;
        return _process is null ? Start() : Send(Line(fan, original)) || Start();
    }

    public void Free(string fan)
    {
        if (_holds.Remove(fan) && _process is not null) Send($"free {fan}");
    }

    public bool Beat() => _process is not null && Send("beat") || Start();

    public void Stop()
    {
        if (_process is null) return;
        Send("bye");
        _process.Dispose();
        _process = null;
    }

    /// <summary>The guard sees the end of its input without a goodbye.</summary>
    public void Abandon()
    {
        if (_process is null && !Start()) return;
        _process!.StandardInput.Close();
        _process.Dispose();
        _process = null;
    }

    static string Line(string fan, FanRegisters original) => string.Create(CultureInfo.InvariantCulture, $"hold {original.Mode} {original.Value} {fan}");

    bool Start()
    {
        Kill();
        try
        {
            ProcessStartInfo start = command();
            (start.UseShellExecute, start.CreateNoWindow) = (false, true);
            (start.RedirectStandardInput, start.RedirectStandardOutput) = (true, true);
            _process = Process.Start(start);
        }
        catch (Exception e) when (e is Win32Exception or IOException) { return false; }
        return _process is not null && _holds.All(h => Send(Line(h.Key, h.Value)));
    }

    bool Send(string line)
    {
        try
        {
            _process!.StandardInput.WriteLine(line);
            _process.StandardInput.Flush();
            Task<string?> answer = _process.StandardOutput.ReadLineAsync();
            if (answer.Wait(Patience) && answer.Result == "ok") return true;
        }
        catch (Exception e) when (e is IOException or AggregateException or InvalidOperationException) { }
        Kill();
        return false;
    }

    /// <summary>Only for a guard that no longer answers.</summary>
    void Kill()
    {
        try { _process?.Kill(); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { } // It has already ended.
        _process?.Dispose();
        _process = null;
    }
}

/// <summary>What the second process does.</summary>
public static class FanGuard
{
    /// <summary>Counted in short waits instead of by the clock, so that sleep does not look like silence.</summary>
    const int SilentWaits = 12;
    const int Attempts = 10;

    public static void Run(TextReader input, TextWriter output) => Run(input, output, () =>
    {
        var source = new LiveSensorSource();
        source.Open(DeviceGroup.Board);
        return (source, source);
    }, TimeSpan.FromSeconds(5));

    internal static void Run(TextReader input, TextWriter output, Func<(IFanChip Chip, IDisposable Owner)> open, TimeSpan wait)
    {
        var lines = new BlockingCollection<string>(); // Not disposed, because the thread below may outlive this method.
        new Thread(() =>
        {
            try { while (input.ReadLine() is { } line) lines.Add(line); }
            catch (IOException) { }
            lines.CompleteAdding();
        }) { IsBackground = true }.Start();

        var holds = new Dictionary<string, FanRegisters>();
        int silent = 0;
        while (true)
        {
            if (lines.TryTake(out string? line, wait))
            {
                silent = 0;
                string[] words = line.Split(' ', 4);
                if (words is ["hold", var mode, var value, var fan]) holds[fan] = new FanRegisters(byte.Parse(mode, CultureInfo.InvariantCulture), byte.Parse(value, CultureInfo.InvariantCulture));
                else if (words is ["free", var free]) holds.Remove(free);
                output.WriteLine("ok");
                output.Flush();
                if (line == "bye") return;
            }
            else if (lines.IsCompleted)
            {
                GiveBack(holds, open, wait);
                return;
            }
            // Keeps what it knows, in case the app wakes up and goes on.
            else if (++silent == SilentWaits) GiveBack(holds, open, wait);
        }
    }

    static void GiveBack(Dictionary<string, FanRegisters> holds, Func<(IFanChip Chip, IDisposable Owner)> open, TimeSpan wait)
    {
        var left = new Dictionary<string, FanRegisters>(holds);
        for (int attempt = 0; left.Count > 0 && attempt < Attempts; attempt++)
        {
            if (attempt > 0) Thread.Sleep(wait / 5);
            try
            {
                (IFanChip chip, IDisposable owner) = open();
                using (owner)
                    foreach ((string fan, FanRegisters original) in left.ToArray())
                        if (chip.Write(fan, original)) left.Remove(fan);
            }
            catch (Exception e) { Trace.TraceWarning($"The fans could not be given back yet: {e.Message}"); }
        }
    }
}
