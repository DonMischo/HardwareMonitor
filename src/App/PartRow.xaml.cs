using System.Windows.Controls;

namespace HardwareMonitor.App;

/// <summary>The CPU or the GPU with its three charts.</summary>
partial class PartRow : UserControl
{
    public PartRow() => InitializeComponent();

    /// <summary>Only the lowest row writes the time axis, because all rows share it.</summary>
    public bool ShowTimes
    {
        get => Temperature.ShowTimes;
        set => Temperature.ShowTimes = Load.ShowTimes = Power.ShowTimes = value;
    }
}
