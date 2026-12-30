using System.Windows.Controls;

namespace HardwareMonitor.App;

/// <summary>One measurement: what it is, its value, and its line over time.</summary>
partial class MetricCell : UserControl
{
    public MetricCell() => InitializeComponent();

    public bool ShowTimes { get => Plot.ShowTimes; set => Plot.ShowTimes = value; }
}
