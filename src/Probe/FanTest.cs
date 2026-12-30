using System.Reflection;
using LibreHardwareMonitor.Hardware;

namespace HardwareMonitor.Probe;

/// <summary>
/// Sets one board fan to a fixed speed for a few seconds, gives it back to the board, and reads in the chip that this worked.
/// </summary>
/// <remarks>
/// The library has two traps. SetSoftware first writes the value it remembers, which is 0 % in the beginning.
/// And when the bus is busy for more than 10 ms it does nothing, without an error, also when it should give the fan back.
/// So the value is known before the first write, and the bus is ours whenever something is written.
/// </remarks>
static class FanTest
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static bool Run(int fan, TextWriter output)
    {
        int index = fan - 1;
        // The speed now decides the test value, so read it once without any chance of writing.
        float now;
        using (var look = new Board(new Known()))
        {
            look.Computer.Accept(new Reader());
            now = look.Control(index).Sensor.Value ?? throw new InvalidOperationException("The board does not report this control.");
        }
        float target = now < 90 ? 100 : 80;

        var known = new Known();
        using var board = new Board(known, target);
        IControl control = board.Control(index);
        object chip = board.Chip;
        MethodInfo readByte = chip.GetType().GetMethod("ReadByte", Private) ?? throw new MissingMethodException("ReadByte");
        ushort modeAt = Registers(chip, "FAN_CONTROL_MODE_REG")[index], speedAt = Registers(chip, "FAN_PWM_COMMAND_REG")[index];
        (byte Mode, byte Speed) InChip() => board.OnBus(() => ((byte)readByte.Invoke(chip, [modeAt])!, (byte)readByte.Invoke(chip, [speedAt])!));

        if (control.SoftwareValue != target) throw new InvalidOperationException("The library does not know the test value. Nothing was changed.");
        (byte Mode, byte Speed) before = InChip();
        output.WriteLine($"Fan #{fan} is at {now:F0} %. Test value: {target:F0} %. In the chip: mode {before.Mode:X2}, value {before.Speed}");
        Show("before", 3);

        try
        {
            board.OnBus(() => { control.SetSoftware(target); return 0; });
            (byte Mode, byte Speed) during = InChip();
            output.WriteLine($"set. In the chip: mode {during.Mode:X2}, value {during.Speed}");
            Show("held", 10);
        }
        finally
        {
            board.OnBus(() => { control.SetDefault(); return 0; });
        }

        (byte Mode, byte Speed) after = InChip();
        // In the automatic mode the board changes the value itself, so only the mode has to be the same.
        bool returned = after.Mode == before.Mode;
        output.WriteLine($"given back: {(returned ? "yes" : "NO")}. In the chip: mode {after.Mode:X2}, value {after.Speed}");
        Show("after", 8);
        return returned;

        void Show(string label, int seconds)
        {
            for (int s = 1; s <= seconds; s++)
            {
                Thread.Sleep(1000);
                board.Computer.Accept(new Reader());
                IEnumerable<string> fans = board.Sensors(SensorType.Fan).Select(f => $"{f.Value,5:F0}");
                output.WriteLine($"{label,-6} {s,2} s   control {control.Sensor.Value,3:F0} %   fans #1 to #7: {string.Join(" ", fans)} rpm   CPU {board.CpuTemperature:F0} °C");
            }
        }
    }

    static ushort[] Registers(object chip, string name) =>
        chip.GetType().GetField(name, Private)?.GetValue(chip) as ushort[] ?? throw new MissingFieldException(name);

    sealed class Board : IDisposable
    {
        readonly Mutex _bus;
        readonly IHardware _chip;

        public Board(Known known, float? value = null)
        {
            if (value is { } v)
                for (int i = 0; i < 7; i++) known.SetValue($"/lpc/nct6798d/0/control/{i}/control/value", v.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Computer = new Computer(known) { IsMotherboardEnabled = true, IsCpuEnabled = true };
            Computer.Open();
            _chip = Computer.Hardware.SelectMany(h => h.SubHardware).First(h => h.HardwareType == HardwareType.SuperIO);
            Chip = _chip.GetType().GetField("_superIO", Private)?.GetValue(_chip) ?? throw new MissingFieldException("_superIO");
            _bus = Mutex.OpenExisting("Global\\Access_ISABUS.HTP.Method");
        }

        public Computer Computer { get; }
        public object Chip { get; }
        public float? CpuTemperature => Computer.Hardware.Where(h => h.HardwareType == HardwareType.Cpu).SelectMany(h => h.Sensors)
            .FirstOrDefault(s => s is { SensorType: SensorType.Temperature, Name: "CPU Package" })?.Value;

        public IEnumerable<ISensor> Sensors(SensorType type) => _chip.Sensors.Where(s => s.SensorType == type).OrderBy(s => s.Index);
        public IControl Control(int index) => Sensors(SensorType.Control).First(s => s.Index == index).Control;

        /// <summary>Waits until the bus is free and keeps it. The library may take it again, because it is the same thread.</summary>
        public T OnBus<T>(Func<T> work)
        {
            bool mine;
            try { mine = _bus.WaitOne(5000); } catch (AbandonedMutexException) { mine = true; }
            if (!mine) throw new TimeoutException("The bus stayed busy for 5 seconds.");
            try { return work(); } finally { _bus.ReleaseMutex(); }
        }

        // Closing gives back every control that is still set.
        public void Dispose() { OnBus(() => { Computer.Close(); return 0; }); _bus.Dispose(); }
    }

    sealed class Known : ISettings
    {
        readonly Dictionary<string, string> _values = [];
        public bool Contains(string name) => _values.ContainsKey(name);
        public void SetValue(string name, string value) => _values[name] = value;
        public string GetValue(string name, string value) => _values.GetValueOrDefault(name, value);
        public void Remove(string name) => _values.Remove(name);
    }

    sealed class Reader : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);
        public void VisitHardware(IHardware hardware) { hardware.Update(); foreach (IHardware sub in hardware.SubHardware) sub.Accept(this); }
        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }
}
