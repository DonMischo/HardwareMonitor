using System.Text.Json;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.Core;

/// <summary>What the board's chip holds for one fan: who decides about the speed, and the speed from 0 to 255.</summary>
public readonly record struct FanRegisters(byte Mode, byte Value)
{
    public static FanRegisters Fixed(int percent) => new(0, (byte)MathF.Round(percent * 2.55f));

    public bool IsFixed => (Mode & 0xF0) == 0;

    /// <summary>In the automatic modes the board changes the speed itself, so only the mode can be compared.</summary>
    public bool Matches(FanRegisters chip) => chip.Mode == Mode && (!IsFixed || chip.Value == Value);
}

/// <summary>The chip that drives the fans. Fans go by the id of their control sensor.</summary>
public interface IFanChip
{
    /// <summary>Empty while the board is not open, and when this app does not know its chip.</summary>
    IReadOnlyList<string> Fans { get; }
    FanRegisters? Read(string fan);
    /// <summary>True only when the chip shows the new content afterwards.</summary>
    bool Write(string fan, FanRegisters content);
}

/// <summary>Gives the fans back to the board when this app no longer can.</summary>
public interface IFanGuard
{
    /// <summary>Must be true before the fan is touched.</summary>
    bool Hold(string fan, FanRegisters original);
    void Free(string fan);
    /// <summary>Tells the guard that this app still watches the fans. False when there is no guard any more.</summary>
    bool Beat();
    /// <summary>All fans are back.</summary>
    void Stop();
    /// <summary>Some fan could not be given back, so the guard has to do it.</summary>
    void Abandon();
}

public enum FanMode { Automatic, Fixed, Paused, Failed }

/// <summary>Why a fan does not run at the speed the user has chosen.</summary>
public enum FanReason { None, TooHot, NoTemperature, Stopped, NotAnswering, Interfered, Unprotected }

/// <param name="Percent">What the user has chosen. Null leaves the fan to the board.</param>
public sealed record FanState(string Id, FanMode Mode, int? Percent, FanReason Reason);

/// <summary>
/// Runs fans at the speeds the user has chosen, at full speed while the PC is hot, and gives them back to the board when nobody can watch them.
/// Everything runs on the thread that reads the sensors.
/// </summary>
public sealed class FanControl(IFanChip chip, IFanGuard guard, FanJournal journal)
{
    /// <summary>Slower than this, some fans stop.</summary>
    public const int Lowest = 40;
    /// <summary>From here on the fans run at full speed. The board is no help: its own curve was seen at 69 % with the CPU this hot.</summary>
    public const int CpuHot = 90, GpuHot = 83;
    const float Cooled = 10;
    static readonly TimeSpan CooledFor = TimeSpan.FromMinutes(1);
    static readonly TimeSpan OldTemperature = TimeSpan.FromSeconds(20);
    const int MissesAllowed = 3, StopsAllowed = 2;

    sealed class Held(FanRegisters original, bool turning)
    {
        public FanRegisters Original => original;
        public bool Turning => turning;
        /// <summary>What the chip has confirmed.</summary>
        public int? Percent;
        public int Stops;
    }

    readonly Dictionary<string, Held> _held = [];
    readonly Dictionary<string, int> _misses = [];
    readonly Dictionary<string, (int Percent, FanReason Why)> _givenUp = [];
    DateTimeOffset? _temperatureAt, _coolSince;
    bool _hot, _recovered;

    public IReadOnlyList<FanState> States { get; private set; } = [];

    /// <returns>Whether <see cref="States"/> changed.</returns>
    public bool Update(DateTimeOffset now, IReadOnlyDictionary<string, int> chosen, GroupSnapshot cpu, GroupSnapshot gpu, GroupSnapshot board)
    {
        if (chip.Fans.Count == 0) return Publish([]);
        if (!_recovered) _recovered = Recover();

        // A new choice is a new try.
        foreach (string fan in _givenUp.Keys.ToArray())
            if (Chosen(fan) != _givenUp[fan].Percent) _givenUp.Remove(fan);

        FanReason pause = ReasonToPause(now, cpu, gpu);
        int? Wanted(string fan) => _givenUp.ContainsKey(fan) || Chosen(fan) is not { } percent ? null : pause switch
        {
            FanReason.None => percent,
            FanReason.TooHot => 100,
            _ => percent == 100 ? 100 : null // Full speed is safe at any temperature.
        };
        int? Chosen(string fan) => chosen.TryGetValue(fan, out int percent) ? Math.Clamp(percent, Lowest, 100) : null;

        bool fresh = board.State == GroupState.Ready && board.Time == now;
        foreach (string fan in chip.Fans)
            if (Wanted(fan) is { } percent) Keep(fan, percent, Chosen(fan)!.Value, board, fresh);
        // Also tries again what could not be given back last time.
        foreach (string fan in _held.Keys.ToArray())
            if (Wanted(fan) is null) Release(fan);

        if (_held.Count > 0)
        {
            if (!guard.Beat())
                foreach (string fan in _held.Keys.ToArray())
                {
                    GiveUp(fan, Chosen(fan) ?? 0, FanReason.Unprotected);
                    Release(fan);
                }
        }
        else if (chosen.Count == 0) guard.Stop();

        return Publish([.. chip.Fans.Select(fan => Chosen(fan) is not { } percent
            ? _held.ContainsKey(fan) ? new FanState(fan, FanMode.Failed, null, FanReason.NotAnswering) : new FanState(fan, FanMode.Automatic, null, FanReason.None)
            : _givenUp.TryGetValue(fan, out var problem) ? new FanState(fan, FanMode.Failed, percent, problem.Why)
            : _held.TryGetValue(fan, out Held? held) && held.Percent == percent ? new FanState(fan, FanMode.Fixed, percent, FanReason.None)
            : new FanState(fan, FanMode.Paused, percent, pause))]);
    }

    bool Publish(FanState[] states)
    {
        if (States.SequenceEqual(states)) return false;
        States = states;
        return true;
    }

    /// <param name="percent">The speed for now, which is higher than the chosen one during heat.</param>
    void Keep(string fan, int percent, int chosen, GroupSnapshot board, bool fresh)
    {
        if (!_held.TryGetValue(fan, out Held? held))
        {
            if (chip.Read(fan) is not { } original)
            {
                Miss(fan, chosen, FanReason.NotAnswering);
                return;
            }
            // Both have to know the way back before the first change.
            if (!journal.Add(fan, original) || !guard.Hold(fan, original))
            {
                guard.Free(fan);
                journal.Remove(fan);
                GiveUp(fan, chosen, FanReason.Unprotected);
                return;
            }
            _held[fan] = held = new Held(original, Speed(board, fan) > 0);
        }

        FanRegisters target = FanRegisters.Fixed(percent);
        if (held.Percent != percent)
        {
            held.Percent = chip.Write(fan, target) ? percent : null;
            if (held.Percent is null) Miss(fan, chosen, FanReason.NotAnswering);
        }
        else if (fresh)
        {
            FanRegisters? found = chip.Read(fan);
            if (found is { } f && target.Matches(f)) _misses.Remove(fan);
            else
            {
                // Sleep resets the chip once. More often than that, something else wants to decide.
                if (!chip.Write(fan, target)) held.Percent = null;
                Miss(fan, chosen, found is null ? FanReason.NotAnswering : FanReason.Interfered);
            }
        }

        if (!fresh || !held.Turning) return;
        held.Stops = Speed(board, fan) == 0 ? held.Stops + 1 : 0;
        if (held.Stops >= StopsAllowed) GiveUp(fan, chosen, FanReason.Stopped);
    }

    void Miss(string fan, int percent, FanReason why)
    {
        _misses[fan] = _misses.GetValueOrDefault(fan) + 1;
        if (_misses[fan] >= MissesAllowed) GiveUp(fan, percent, why);
    }

    void GiveUp(string fan, int percent, FanReason why)
    {
        _misses.Remove(fan);
        _givenUp[fan] = (percent, why);
    }

    void Release(string fan)
    {
        Held held = _held[fan];
        held.Percent = null;
        if (!chip.Write(fan, held.Original)) return;
        _held.Remove(fan);
        guard.Free(fan);
        journal.Remove(fan);
    }

    /// <summary>For sleep and for the end. The next update sets the fans again.</summary>
    /// <returns>Whether the chip has confirmed it for every fan.</returns>
    public bool ReleaseAll()
    {
        for (int attempt = 0; _held.Count > 0 && attempt < 3; attempt++)
        {
            if (attempt > 0) Thread.Sleep(50);
            foreach (string fan in _held.Keys.ToArray()) Release(fan);
        }
        return _held.Count == 0;
    }

    public void Close()
    {
        if (ReleaseAll()) guard.Stop();
        else guard.Abandon();
    }

    /// <summary>If this app and its guard were ended together, a fan still runs at a fixed speed that nobody watches.</summary>
    bool Recover()
    {
        bool done = true;
        foreach ((string fan, FanRegisters original) in journal.Entries.ToArray())
        {
            if (chip.Fans.Contains(fan))
            {
                if (chip.Read(fan) is not { } now) { done = false; continue; }
                // The file could hold anything, so it may not slow a fan down for good.
                FanRegisters safe = original.IsFixed && original.Value < FanRegisters.Fixed(Lowest).Value ? FanRegisters.Fixed(100) : original;
                if (now.IsFixed && !chip.Write(fan, safe)) { done = false; continue; }
            }
            journal.Remove(fan);
        }
        return done;
    }

    FanReason ReasonToPause(DateTimeOffset now, GroupSnapshot cpu, GroupSnapshot gpu)
    {
        float? cpuNow = Temperature(cpu, "CPU Package");
        if (cpuNow is not null) _temperatureAt = cpu.Time;
        if (_temperatureAt is not { } at || now - at > OldTemperature) return FanReason.NoTemperature;

        float over = MathF.Max(cpuNow - CpuHot ?? 0 - Cooled, Temperature(gpu, "GPU Core") - GpuHot ?? float.MinValue);
        if (over >= 0) (_hot, _coolSince) = (true, null);
        else if (over >= -Cooled) _coolSince = null;
        else if (_hot && now - (_coolSince ??= now) >= CooledFor) _hot = false;
        return _hot ? FanReason.TooHot : FanReason.None;
    }

    static float? Temperature(GroupSnapshot group, string name)
    {
        foreach ((SensorInfo sensor, float? value) in group.Readings)
            if (sensor.Type == SensorType.Temperature && sensor.Name == name) return value;
        return null;
    }

    /// <summary>The board counts its fans and its controls in the same order.</summary>
    public static string SpeedSensorOf(string fan) => fan.Replace("/control/", "/fan/");

    static float? Speed(GroupSnapshot board, string fan)
    {
        string id = SpeedSensorOf(fan);
        foreach ((SensorInfo sensor, float? value) in board.Readings)
            if (sensor.Id == id) return value;
        return null;
    }
}

/// <summary>Remembers on disk how the board had its fans, until they are given back.</summary>
public sealed class FanJournal(string? path)
{
    readonly Dictionary<string, FanRegisters> _entries = Load(path);

    public IReadOnlyDictionary<string, FanRegisters> Entries => _entries;

    public bool Add(string fan, FanRegisters original)
    {
        _entries[fan] = original;
        return Save();
    }

    public void Remove(string fan)
    {
        if (_entries.Remove(fan)) Save();
    }

    static Dictionary<string, FanRegisters> Load(string? path)
    {
        try { return path is not null && File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, FanRegisters>>(File.ReadAllText(path)) ?? [] : []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    bool Save()
    {
        if (path is null) return true;
        try
        {
            if (_entries.Count == 0) File.Delete(path);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                File.WriteAllText(path, JsonSerializer.Serialize(_entries));
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>Stands in for the board while a recording plays. Nothing is really set.</summary>
public sealed class SimulatedFans(Recording recording) : IFanChip, IFanGuard
{
    readonly Dictionary<string, FanRegisters> _content = recording.Devices.SelectMany(d => d.Sensors)
        .Where(s => s.Id.StartsWith("/lpc/") && s.Type == nameof(SensorType.Control)).ToDictionary(s => s.Id, _ => new FanRegisters(0x40, 255));

    public IReadOnlyList<string> Fans => [.. _content.Keys];
    public FanRegisters? Read(string fan) => _content[fan];
    public bool Write(string fan, FanRegisters content) { _content[fan] = content; return true; }
    public bool Hold(string fan, FanRegisters original) => true;
    public void Free(string fan) { }
    public bool Beat() => true;
    public void Stop() { }
    public void Abandon() { }
}
