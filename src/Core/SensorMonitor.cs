using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace HardwareMonitor.Core;

public enum PollMode { Window, Tray }

public static class PollRates
{
    public static TimeSpan Interval(DeviceGroup group, PollMode mode) => TimeSpan.FromSeconds((group, mode) switch
    {
        (DeviceGroup.Cpu or DeviceGroup.Gpu, PollMode.Window) => 1,
        (DeviceGroup.Cpu or DeviceGroup.Gpu, _) => 5,
        (_, PollMode.Window) => 2,
        (DeviceGroup.Storage, _) => 60,
        _ => 10
    });
}

public enum GroupState { Opening, Ready, Failed }

public sealed record GroupSnapshot(
    GroupState State, DateTimeOffset? Time, IReadOnlyList<SensorReading> Readings, IReadOnlyList<LimitCheck> Limits, string? Error)
{
    public static readonly GroupSnapshot Opening = new(GroupState.Opening, null, [], [], null);
}

/// <summary>The latest value of every sensor. Immutable, so the UI can use it without locking.</summary>
public sealed record Snapshot(DateTimeOffset Time, ImmutableDictionary<DeviceGroup, GroupSnapshot> Groups, IReadOnlyList<Alert> Alerts)
{
    /// <summary>The fans that can be set. Empty when there are none, or while the board is opening.</summary>
    public IReadOnlyList<FanState> Fans { get; init; } = [];
}

/// <summary>
/// Opens the sensors in the background and reads each group at its own rate on one thread.
/// All events are raised on that thread.
/// </summary>
public sealed class SensorMonitor : IDisposable
{
    /// <summary>Waking up this much too late means that the PC slept.</summary>
    static readonly TimeSpan Slept = TimeSpan.FromSeconds(20);
    static readonly DeviceGroup[] AllGroups = Enum.GetValues<DeviceGroup>();

    readonly ISensorSource _source;
    readonly FanControl? _fans;
    readonly ManualResetEventSlim _fansReleased = new();
    readonly AlertEngine _alerts = new();
    readonly ConcurrentQueue<(DeviceGroup Group, string? Error)> _opened = new();
    readonly Dictionary<DeviceGroup, DateTimeOffset> _due = [];
    readonly AutoResetEvent _wake = new(false);
    readonly CancellationTokenSource _stop = new();
    ImmutableDictionary<DeviceGroup, GroupSnapshot> _groups = AllGroups.ToImmutableDictionary(g => g, _ => GroupSnapshot.Opening);
    Thread? _reader;
    Task _opener = Task.CompletedTask;
    volatile Settings _settings;
    volatile PollMode _mode;
    volatile bool _suspended;

    public SensorMonitor(ISensorSource source, Settings settings, PollMode mode = PollMode.Window, FanControl? fans = null)
    {
        _source = source;
        _fans = fans;
        _settings = settings;
        _mode = mode;
    }

    public SensorHistory History { get; } = new();

    /// <summary>Changes apply from the next read, and to the fans at once.</summary>
    public Settings Settings
    {
        get => _settings;
        set { _settings = value; _wake.Set(); }
    }

    /// <summary>Slower in the tray. Switching to the window reads everything that is overdue at the faster rate at once.</summary>
    public PollMode Mode
    {
        get => _mode;
        set { _mode = value; _wake.Set(); }
    }

    /// <summary>Completes when the sensors are closed. Wait for it before the process ends, so no read is cut off halfway.</summary>
    public Task Closed { get; private set; } = Task.CompletedTask;

    public event Action<Snapshot>? SnapshotReady;
    public event Action<Alert>? AlertRaised;
    public event Action<Alert>? AlertCleared;

    public void Start()
    {
        if (_reader is not null) throw new InvalidOperationException("Already started.");
        _opener = StartOpening();
        _reader = new Thread(Run) { IsBackground = true, Name = "Sensor reader" };
        _reader.Start();
    }

    /// <summary>The PC is about to sleep. Returns when the board has its fans back, or after two seconds.</summary>
    public void Suspend()
    {
        if (_fans is null || _reader is null) return;
        _fansReleased.Reset();
        _suspended = true;
        _wake.Set();
        _fansReleased.Wait(TimeSpan.FromSeconds(2));
    }

    public void Resume()
    {
        _suspended = false;
        _wake.Set();
    }

    internal Func<Action, Task> RunOpener { get; init; } = open => Task.Factory.StartNew(open, TaskCreationOptions.LongRunning);
    Task StartOpening() => RunOpener(OpenGroups);

    /// <summary>Memory can take many seconds, so this runs beside the reader: finished groups already deliver values.</summary>
    internal void OpenGroups()
    {
        foreach (DeviceGroup group in AllGroups)
        {
            if (_stop.IsCancellationRequested) return;
            string? error = null;
            try { _source.Open(group); }
            catch (Exception e) { error = e.Message; }
            _opened.Enqueue((group, error));
            _wake.Set();
        }
    }

    void Run()
    {
        WaitHandle[] signals = [_wake, _stop.Token.WaitHandle];
        while (!_stop.IsCancellationRequested)
        {
            Tick(DateTimeOffset.UtcNow);
            DateTimeOffset before = DateTimeOffset.UtcNow;
            int wait = UntilNextRead(before);
            WaitHandle.WaitAny(signals, wait);
            if (wait != Timeout.Infinite && DateTimeOffset.UtcNow - before > TimeSpan.FromMilliseconds(wait) + Slept) Reopen();
        }
    }

    /// <summary>Reads the groups that are due and publishes one snapshot if anything changed.</summary>
    internal void Tick(DateTimeOffset now)
    {
        bool changed = false;
        List<Alert> raised = [], cleared = [];

        while (_opened.TryDequeue(out var opened))
        {
            changed = true;
            if (opened.Error is null) _due[opened.Group] = now;
            else _groups = _groups.SetItem(opened.Group, GroupSnapshot.Opening with { State = GroupState.Failed, Error = opened.Error });
        }

        foreach ((DeviceGroup group, DateTimeOffset due) in _due.ToArray())
        {
            TimeSpan interval = PollRates.Interval(group, _mode);
            // Due too far ahead means the rate went up or the clock was set back.
            if (due > now && due - now <= interval) continue;
            _due[group] = Next(now, interval);
            changed = true;

            GroupSnapshot snapshot = Read(group, now);
            _groups = _groups.SetItem(group, snapshot);
            if (snapshot.State != GroupState.Ready) continue;

            History.Add(group, now, snapshot.Readings);
            var (up, down) = _alerts.Update(group, now, snapshot.Limits);
            raised.AddRange(up);
            cleared.AddRange(down);
        }

        changed |= UpdateFans(now);
        if (!changed) return;
        SnapshotReady?.Invoke(new Snapshot(now, _groups, _alerts.Active) { Fans = _fans?.States ?? [] });
        foreach (Alert alert in raised) AlertRaised?.Invoke(alert);
        foreach (Alert alert in cleared) AlertCleared?.Invoke(alert);
    }

    bool UpdateFans(DateTimeOffset now)
    {
        if (_fans is null) return false;
        if (_suspended)
        {
            _fans.ReleaseAll();
            _fansReleased.Set();
            return false;
        }
        // While the board is opening, its chip belongs to the thread that opens it.
        return _groups[DeviceGroup.Board].State != GroupState.Opening
            && _fans.Update(now, _settings.Fans, _groups[DeviceGroup.Cpu], _groups[DeviceGroup.Gpu], _groups[DeviceGroup.Board]);
    }

    /// <summary>Some chips stop answering, or answer wrongly, after the PC has slept until they are set up again.</summary>
    internal void Reopen()
    {
        _suspended = false; // Windows does not always say that the PC is awake again.
        if (!_opener.IsCompleted) return;
        _fans?.ReleaseAll();
        _opened.Clear();
        _due.Clear();
        _groups = AllGroups.ToImmutableDictionary(g => g, _ => GroupSnapshot.Opening);
        _opener = StartOpening();
    }

    GroupSnapshot Read(DeviceGroup group, DateTimeOffset now)
    {
        try
        {
            IReadOnlyList<SensorReading> readings = _source.Read(group);
            return new GroupSnapshot(GroupState.Ready, now, readings, Limits.Check(readings, _settings.Limits), null);
        }
        catch (Exception e)
        {
            // Keep the time of the last good read. The next turn tries again.
            return new GroupSnapshot(GroupState.Failed, _groups[group].Time, [], [], e.Message);
        }
    }

    /// <summary>Whole multiples of the interval, so that groups wake the CPU together and sleep causes no backlog.</summary>
    static DateTimeOffset Next(DateTimeOffset now, TimeSpan interval) =>
        new((now.UtcTicks / interval.Ticks + 1) * interval.Ticks, TimeSpan.Zero);

    int UntilNextRead(DateTimeOffset now)
    {
        if (_due.Count == 0) return Timeout.Infinite; // Opening a group wakes us.
        double ms = Math.Ceiling((_due.Values.Min() - now).TotalMilliseconds);
        return (int)Math.Clamp(ms, 0, 60_000);
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        // An event handler may dispose the monitor, for example when the user quits from an alert.
        // It then runs on the reader itself, which cannot wait for itself and has finished reading.
        if (Thread.CurrentThread != _reader) _reader?.Join();
        _fans?.Close();
        // An open in progress cannot be interrupted. Close the sensors when it is done instead of blocking the exit.
        Closed = _opener.ContinueWith(_ => _source.Dispose(), TaskScheduler.Default);
        Closed.Wait(TimeSpan.FromSeconds(2));
    }
}
