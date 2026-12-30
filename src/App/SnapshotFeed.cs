using System.Windows.Threading;
using HardwareMonitor.Core;

namespace HardwareMonitor.App;

/// <summary>
/// Brings snapshots from the reader thread to the window thread. If that is busy, older ones are skipped.
/// Also reports the last one again once it is old, so that nobody keeps showing it as current.
/// </summary>
sealed class SnapshotFeed : IDisposable
{
    readonly SensorMonitor _monitor;
    readonly Dispatcher _dispatcher;
    readonly DispatcherTimer _staleCheck;
    Snapshot? _latest;
    int _pending;

    public SnapshotFeed(SensorMonitor monitor, Dispatcher dispatcher)
    {
        _monitor = monitor;
        _dispatcher = dispatcher;
        monitor.SnapshotReady += OnSnapshot;
        _staleCheck = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background,
            (_, _) => { if (Latest is { } s && DashboardBuilder.IsStale(s, DateTimeOffset.UtcNow)) Updated?.Invoke(); }, dispatcher);
    }

    public Snapshot? Latest => Volatile.Read(ref _latest);

    /// <summary>Raised on the window thread.</summary>
    public event Action? Updated;

    void OnSnapshot(Snapshot snapshot)
    {
        Volatile.Write(ref _latest, snapshot);
        if (Interlocked.Exchange(ref _pending, 1) == 0)
            _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                Volatile.Write(ref _pending, 0);
                Updated?.Invoke();
            });
    }

    public void Dispose()
    {
        _staleCheck.Stop();
        _monitor.SnapshotReady -= OnSnapshot;
    }
}
