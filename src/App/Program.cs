using HardwareMonitor.Core;

namespace HardwareMonitor.App;

static class Program
{
    /// <summary>Makes this process the guard of another copy's fans. Only the app itself starts it this way.</summary>
    public const string GuardFans = "--fan-guard";

    [STAThread]
    static void Main(string[] args)
    {
        if (args is [GuardFans]) FanGuard.Run(Console.In, Console.Out);
        else RunApp();
    }

    /// <summary>On its own, so that the guard does not load the window system.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void RunApp()
    {
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
