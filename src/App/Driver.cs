using Microsoft.Win32;

namespace HardwareMonitor.App;

enum DriverState { Missing, Outdated, Ready }

/// <summary>Looks for the PawnIO driver. The sensor library looks only once per start, so it cannot tell when the user has just installed it.</summary>
static class Driver
{
    public const string Website = "https://pawnio.eu/";
    /// <summary>The oldest version that the sensor library's own app accepts.</summary>
    static readonly Version Oldest = new(2, 0);

    public static DriverState Detect()
    {
        foreach (RegistryView view in (RegistryView[])[RegistryView.Registry64, RegistryView.Registry32])
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using RegistryKey? key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            if (key?.GetValue("DisplayVersion") is string version) return Judge(version);
        }
        return DriverState.Missing;
    }

    internal static DriverState Judge(string version) =>
        !Version.TryParse(version, out Version? v) ? DriverState.Missing : v < Oldest ? DriverState.Outdated : DriverState.Ready;
}
