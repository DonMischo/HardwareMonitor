using System.Reflection;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.Core;

/// <summary>
/// Writes the fan registers of the NCT6798D, the one chip this was tried on. The other chips keep their fans to themselves.
/// </summary>
/// <remarks>
/// The library's own fan control is not used, for three reasons found in version 0.9.6: it first writes 0 %, it silently does nothing
/// when the bus is busy, also when it should give a fan back, and after it was opened again it takes a speed set before for the board's own.
/// Its register access is private, so this looks for it by name and finds no fans if a later version has changed it.
/// </remarks>
sealed class NuvotonFans : IFanChip
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic, Public = BindingFlags.Instance | BindingFlags.Public;
    static readonly TimeSpan BusPatience = TimeSpan.FromSeconds(1);

    readonly Dictionary<string, (ushort Mode, ushort Speed)> _registers = [];
    readonly Func<ushort, byte> _read;
    readonly Action<ushort, byte> _write;
    readonly Mutex _bus;

    NuvotonFans(IHardware board, object chip, Mutex bus)
    {
        _bus = bus;
        _read = Method("ReadByte").CreateDelegate<Func<ushort, byte>>(chip);
        _write = Method("WriteByte").CreateDelegate<Action<ushort, byte>>(chip);
        ushort[] modes = Registers("FAN_CONTROL_MODE_REG"), speeds = Registers("FAN_PWM_COMMAND_REG");
        foreach (ISensor control in board.Sensors.Where(s => s.SensorType == SensorType.Control && s.Index < modes.Length).OrderBy(s => s.Index))
            _registers[control.Identifier.ToString()] = (modes[control.Index], speeds[control.Index]);
        Fans = [.. _registers.Keys];

        MethodInfo Method(string name) => chip.GetType().GetMethod(name, Private) ?? throw new MissingMethodException(name);
        ushort[] Registers(string name) => chip.GetType().GetField(name, Private)?.GetValue(chip) as ushort[] ?? throw new MissingFieldException(name);
    }

    public IReadOnlyList<string> Fans { get; }

    /// <summary>Null when the board has another chip, or when the driver or the admin rights are missing.</summary>
    public static NuvotonFans? Find(IComputer computer)
    {
        foreach (IHardware board in computer.Hardware.SelectMany(h => h.SubHardware).Where(h => h.HardwareType == HardwareType.SuperIO))
        {
            object? chip = board.GetType().GetField("_superIO", Private)?.GetValue(board);
            if (chip?.GetType().GetProperty("Chip", Public)?.GetValue(chip)?.ToString() != "NCT6798D") continue;
            try { return new NuvotonFans(board, chip, Mutex.OpenExisting(@"Global\Access_ISABUS.HTP.Method")); }
            catch (Exception e) when (e is MissingMemberException or ArgumentException or WaitHandleCannotBeOpenedException or UnauthorizedAccessException) { return null; }
        }
        return null;
    }

    public FanRegisters? Read(string fan) => !_registers.TryGetValue(fan, out var at) ? null
        : OnBus<FanRegisters?>(() => new FanRegisters(_read(at.Mode), _read(at.Speed)), null);

    public bool Write(string fan, FanRegisters content) => _registers.TryGetValue(fan, out var at) && OnBus(() =>
    {
        _write(at.Mode, content.Mode);
        _write(at.Speed, content.Value);
        return content.Matches(new FanRegisters(_read(at.Mode), _read(at.Speed)));
    }, false);

    /// <summary>Every program that reads this chip takes turns through the same lock.</summary>
    T OnBus<T>(Func<T> work, T otherwise)
    {
        bool mine;
        try { mine = _bus.WaitOne(BusPatience); }
        catch (AbandonedMutexException) { mine = true; } // Another program ended while it had the bus.
        if (!mine) return otherwise;
        try { return work(); }
        finally { _bus.ReleaseMutex(); }
    }
}
