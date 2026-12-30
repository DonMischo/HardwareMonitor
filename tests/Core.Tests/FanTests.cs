using System.Collections.Immutable;
using LibreHardwareMonitor.Hardware;
using static HardwareMonitor.Core.Tests.TestData;

namespace HardwareMonitor.Core.Tests;

/// <summary>A board with two fans that does what each test needs.</summary>
sealed class FakeBoard : IFanChip, IFanGuard, IDisposable
{
    public const string A = "/lpc/x/0/control/0", B = "/lpc/x/0/control/1";
    public static readonly FanRegisters Auto = new(0x40, 255);
    public readonly Dictionary<string, FanRegisters> Chip = new() { [A] = Auto, [B] = Auto };
    public readonly Dictionary<string, FanRegisters> Guarded = [];
    public readonly List<string> Log = [];
    public bool Open = true, Busy, GuardWorks = true, Stopped, Abandoned;

    public IReadOnlyList<string> Fans => Open ? [A, B] : [];
    public FanRegisters? Read(string fan) => Open && !Busy ? Chip[fan] : null;
    public bool Write(string fan, FanRegisters content)
    {
        if (!Open || Busy) return false;
        Log.Add($"write {fan[^1]} {content.Mode:X2} {content.Value}");
        Chip[fan] = content;
        return true;
    }
    public bool Hold(string fan, FanRegisters original) { Log.Add($"hold {fan[^1]}"); if (GuardWorks) Guarded[fan] = original; return GuardWorks; }
    public void Free(string fan) => Guarded.Remove(fan);
    public bool Beat() => GuardWorks;
    public void Stop() => Stopped = true;
    public void Abandon() => Abandoned = true;
    public void Dispose() { }
}

public class FanTests
{
    readonly FakeBoard _board = new();
    readonly FanControl _fans;
    ImmutableDictionary<string, int> _chosen = ImmutableDictionary<string, int>.Empty;
    float? _cpu = 60, _gpu = 50, _rpm = 900;
    double _time;

    public FanTests() => _fans = new FanControl(_board, _board, new FanJournal(null));

    static GroupSnapshot Group(DateTimeOffset now, params SensorReading[] readings) => new(GroupState.Ready, now, readings, [], null);

    void Pass(double seconds = 2)
    {
        for (double end = _time + seconds; _time < end;)
        {
            DateTimeOffset now = Start.AddSeconds(_time += 2);
            _fans.Update(now, _chosen,
                Group(now, new SensorReading(Sensor("/cpu", name: "CPU Package"), _cpu)),
                Group(now, new SensorReading(Sensor("/gpu", DeviceGroup.Gpu, name: "GPU Core"), _gpu)),
                Group(now, new SensorReading(Sensor("/lpc/x/0/fan/0", DeviceGroup.Board, SensorType.Fan), _rpm)));
        }
    }

    FanState State => _fans.States[0];
    void Choose(int percent) => _chosen = _chosen.SetItem(FakeBoard.A, percent);

    [Fact]
    public void Nothing_is_written_until_the_user_chooses_a_speed()
    {
        Pass(60);
        Assert.Empty(_board.Log);
        Assert.Equal(FanMode.Automatic, State.Mode);
    }

    [Fact]
    public void The_guard_knows_the_way_back_before_the_fan_is_touched()
    {
        Choose(80);
        Pass();
        Assert.Equal<string>(["hold 0", "write 0 00 204"], _board.Log);
        Assert.Equal(FakeBoard.Auto, _board.Guarded[FakeBoard.A]);
        Assert.Equal(new FanState(FakeBoard.A, FanMode.Fixed, 80, FanReason.None), State);
        Assert.Equal(FakeBoard.Auto, _board.Chip[FakeBoard.B]);
        Pass(60);
        Assert.Equal(2, _board.Log.Count); // It only looks from now on.
    }

    [Fact]
    public void Automatic_gives_the_fan_back()
    {
        Choose(80);
        Pass();
        _chosen = _chosen.Clear();
        Pass();
        Assert.Equal((FakeBoard.Auto, FanMode.Automatic), (_board.Chip[FakeBoard.A], State.Mode));
        Assert.Empty(_board.Guarded);
        Assert.True(_board.Stopped);
    }

    [Theory]
    [InlineData(0, 102)]
    [InlineData(-5, 102)]
    [InlineData(500, 255)]
    public void A_speed_from_the_file_stays_within_what_is_safe(int percent, byte value)
    {
        Choose(percent);
        Pass();
        Assert.Equal(value, _board.Chip[FakeBoard.A].Value);
    }

    [Fact]
    public void Without_a_guard_no_fan_is_touched()
    {
        _board.GuardWorks = false;
        Choose(80);
        Pass(20);
        Assert.Equal<string>(["hold 0"], _board.Log);
        Assert.Equal((FanMode.Failed, FanReason.Unprotected), (State.Mode, State.Reason));
    }

    [Fact]
    public void A_lost_guard_ends_the_fixed_speed()
    {
        Choose(80);
        Pass();
        _board.GuardWorks = false;
        Pass();
        Assert.Equal((FakeBoard.Auto, FanReason.Unprotected), (_board.Chip[FakeBoard.A], State.Reason));
    }

    [Theory]
    [InlineData(90f, 50f)]
    [InlineData(60f, 83f)]
    [InlineData(null, 83f)]
    public void Heat_brings_full_speed_until_it_has_been_cool_for_a_minute(float? cpu, float gpu)
    {
        Choose(50);
        Pass();
        (_cpu, _gpu) = (cpu, gpu);
        Pass();
        Assert.Equal((FanRegisters.Fixed(100), FanMode.Paused, FanReason.TooHot, 50), (_board.Chip[FakeBoard.A], State.Mode, State.Reason, State.Percent));
        (_cpu, _gpu) = (81, 50); // Cooler, but not by much.
        Pass(120);
        Assert.Equal(FanMode.Paused, State.Mode);
        _cpu = 70;
        Pass(50);
        Assert.Equal(FanMode.Paused, State.Mode);
        Pass(20);
        Assert.Equal((FanRegisters.Fixed(50), FanMode.Fixed), (_board.Chip[FakeBoard.A], State.Mode));
    }

    [Theory]
    [InlineData(100f)]
    [InlineData(null)]
    public void Full_speed_is_never_taken_away(float? cpu)
    {
        Choose(100);
        _cpu = cpu; // From the start, and for longer than an old temperature counts.
        Pass(60);
        Assert.Equal<string>(["hold 0", "write 0 00 255"], _board.Log);
        Assert.Equal(FanMode.Fixed, State.Mode);
    }

    [Fact]
    public void A_fan_that_stops_during_heat_stays_given_back()
    {
        Choose(50);
        Pass();
        (_cpu, _rpm) = (95, 0);
        Pass(20);
        Assert.Equal((FakeBoard.Auto, FanReason.Stopped, 50), (_board.Chip[FakeBoard.A], State.Reason, State.Percent));
    }

    [Fact]
    public void Without_a_cpu_temperature_the_board_decides()
    {
        _cpu = null;
        Choose(50);
        Pass(10);
        Assert.Empty(_board.Log);
        _cpu = 60;
        Pass();
        Assert.Equal(FanMode.Fixed, State.Mode);
        _cpu = null;
        Pass(10);
        Assert.Equal(FanMode.Fixed, State.Mode); // One missed value is no reason.
        Pass(20);
        Assert.Equal((FakeBoard.Auto, FanReason.NoTemperature), (_board.Chip[FakeBoard.A], State.Reason));
    }

    [Fact]
    public void A_fan_that_stops_is_given_back_until_the_user_chooses_again()
    {
        Choose(40);
        Pass();
        _rpm = 0;
        Pass();
        Assert.Equal(FanMode.Fixed, State.Mode);
        Pass();
        Assert.Equal((FakeBoard.Auto, FanReason.Stopped), (_board.Chip[FakeBoard.A], State.Reason));
        _rpm = 900;
        Pass(120);
        Assert.Equal(FanMode.Failed, State.Mode);
        Choose(60);
        Pass();
        Assert.Equal(FanMode.Fixed, State.Mode);
    }

    [Fact]
    public void A_reset_chip_is_set_again_but_a_rival_wins()
    {
        Choose(80);
        Pass();
        _board.Chip[FakeBoard.A] = FakeBoard.Auto;
        Pass(4);
        Assert.Equal((new FanRegisters(0, 204), FanMode.Fixed), (_board.Chip[FakeBoard.A], State.Mode));
        for (int i = 0; i < 3; i++)
        {
            _board.Chip[FakeBoard.A] = new FanRegisters(0, 10);
            Pass();
        }
        Assert.Equal((FakeBoard.Auto, FanReason.Interfered), (_board.Chip[FakeBoard.A], State.Reason));
    }

    [Fact]
    public void A_busy_bus_does_not_lose_the_way_back()
    {
        Choose(80);
        Pass();
        _board.Busy = true;
        _chosen = _chosen.Clear();
        Pass();
        Assert.Equal(FanMode.Failed, State.Mode);
        Assert.NotEmpty(_board.Guarded);
        _board.Busy = false;
        Pass();
        Assert.Equal((FakeBoard.Auto, FanMode.Automatic), (_board.Chip[FakeBoard.A], State.Mode));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void At_the_end_the_guard_takes_over_only_what_could_not_be_given_back(bool busy)
    {
        Choose(80);
        Pass();
        _board.Busy = busy;
        _fans.Close();
        Assert.Equal((!busy, busy), (_board.Stopped, _board.Abandoned));
        if (!busy) Assert.Equal(FakeBoard.Auto, _board.Chip[FakeBoard.A]);
    }

    [Theory]
    [InlineData(0x40, 200, 0x40, 200)]
    [InlineData(0, 10, 0, 255)] // A changed file must not slow a fan down for good.
    public void After_a_crash_of_both_the_next_start_gives_the_fan_back(byte mode, byte value, byte expectedMode, byte expectedValue)
    {
        string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.json");
        try
        {
            Assert.True(new FanJournal(file).Add(FakeBoard.A, new FanRegisters(mode, value)));
            _board.Chip[FakeBoard.A] = FanRegisters.Fixed(40);
            var next = new FanControl(_board, _board, new FanJournal(file));
            GroupSnapshot empty = Group(Start);
            next.Update(Start, _chosen, empty, empty, empty);
            Assert.Equal(new FanRegisters(expectedMode, expectedValue), _board.Chip[FakeBoard.A]);
            Assert.False(File.Exists(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void The_monitor_gives_fans_back_for_sleep_and_at_the_end()
    {
        string control = FakeBoard.A;
        var source = new FakeSource
        {
            OnRead = g => g == DeviceGroup.Cpu ? [new(Sensor("/cpu", name: "CPU Package"), 60)] : [new(Sensor($"/{g}", g), 1)]
        };
        var monitor = new SensorMonitor(source, new Settings().SetFan(control, 70), PollMode.Window, _fans);
        using var set = new ManualResetEventSlim();
        monitor.SnapshotReady += s => { if (s.Fans.FirstOrDefault()?.Mode == FanMode.Fixed) set.Set(); };
        monitor.Start();
        Assert.True(set.Wait(5000));
        monitor.Suspend();
        Assert.Equal(FakeBoard.Auto, _board.Chip[control]);
        set.Reset();
        monitor.Resume();
        Assert.True(set.Wait(5000));
        monitor.Settings = monitor.Settings.SetFan(control, 50);
        Assert.True(SpinWait.SpinUntil(() => _board.Chip[control].Value == 128, 500)); // At once, not at the next read.
        monitor.Dispose();
        Assert.Equal(FakeBoard.Auto, _board.Chip[control]);
        Assert.True(_board.Stopped);
    }
}

public class FanGuardTests
{
    readonly FakeBoard _board = new();
    readonly StringWriter _answers = new();

    void Guard(TextReader input) => FanGuard.Run(input, _answers, () => (_board, _board), TimeSpan.FromMilliseconds(10));

    [Theory]
    [InlineData("hold 64 255 /lpc/x/0/control/0", true)]
    [InlineData("hold 64 255 /lpc/x/0/control/0\nfree /lpc/x/0/control/0", false)]
    [InlineData("hold 64 255 /lpc/x/0/control/0\nbye", false)]
    public void Gives_back_what_is_still_held_when_the_app_is_gone(string said, bool givesBack)
    {
        _board.Chip[FakeBoard.A] = FanRegisters.Fixed(40);
        Guard(new StringReader(said));
        Assert.Equal(givesBack ? FakeBoard.Auto : FanRegisters.Fixed(40), _board.Chip[FakeBoard.A]);
    }

    [Fact]
    public async Task Tries_again_while_the_chip_is_busy()
    {
        (_board.Chip[FakeBoard.A], _board.Busy) = (FanRegisters.Fixed(40), true);
        Task guard = Task.Run(() => Guard(new StringReader("hold 64 255 /lpc/x/0/control/0")));
        await Task.Delay(5);
        _board.Busy = false;
        await guard;
        Assert.Equal(FakeBoard.Auto, _board.Chip[FakeBoard.A]);
    }

    [Fact]
    public async Task Gives_back_when_the_app_hangs_and_again_if_it_hangs_again()
    {
        var said = new System.IO.Pipes.AnonymousPipeServerStream();
        using var app = new StreamWriter(said) { AutoFlush = true };
        Task guard = Task.Run(() => Guard(new StreamReader(new System.IO.Pipes.AnonymousPipeClientStream(said.GetClientHandleAsString()))));
        app.WriteLine("hold 64 255 /lpc/x/0/control/0");
        for (int i = 0; i < 2; i++)
        {
            _board.Chip[FakeBoard.A] = FanRegisters.Fixed(40);
            app.WriteLine("beat");
            Assert.True(SpinWait.SpinUntil(() => _board.Chip[FakeBoard.A] == FakeBoard.Auto, 5000));
        }
        app.WriteLine("bye");
        await guard.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
