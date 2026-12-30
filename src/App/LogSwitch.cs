using System.Windows.Threading;
using HardwareMonitor.Core;

namespace HardwareMonitor.App;

/// <summary>Starts and stops the log for the window and the tray menu. It is always off when the app starts.</summary>
sealed class LogSwitch : IDisposable
{
    readonly SensorLog _log;
    readonly SensorMonitor _monitor;

    public LogSwitch(SensorMonitor monitor, SensorLog log, Dispatcher dispatcher)
    {
        (_monitor, _log) = (monitor, log);
        monitor.SnapshotReady += log.Write;
        log.Failed += reason => dispatcher.BeginInvoke(() =>
        {
            Changed?.Invoke();
            Ended?.Invoke("The log has stopped", reason, true);
        });
    }

    public bool IsOn => _log.IsRunning;
    public event Action? Changed;
    /// <summary>Carries a title, a text and whether it is a problem.</summary>
    public event Action<string, string, bool>? Ended;

    public void Toggle()
    {
        if (!IsOn)
        {
            Settings settings = _monitor.Settings;
            _log.Start(r => !settings.IsHidden(r.Sensor, _monitor.History.Extremes(r.Sensor)?.High));
        }
        else if (_log.Stop() is { } file) Ended?.Invoke("The log is saved", file, false);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _monitor.SnapshotReady -= _log.Write;
        _log.Dispose();
    }
}
