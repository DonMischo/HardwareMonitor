using System.IO;
using HardwareMonitor.Core;

namespace HardwareMonitor.App;

/// <summary>The one place that changes the settings: for the running monitor and in the file.</summary>
sealed class Preferences(SensorMonitor monitor, SettingsStore store)
{
    public Settings Current => monitor.Settings;

    public event Action? Changed;
    /// <summary>The change applies, but will be gone after a restart. Carries the reason.</summary>
    public event Action<string>? SaveFailed;

    public void Change(Func<Settings, Settings> change)
    {
        monitor.Settings = change(monitor.Settings);
        try { store.Save(monitor.Settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SaveFailed?.Invoke(e.Message); }
        Changed?.Invoke();
    }
}
