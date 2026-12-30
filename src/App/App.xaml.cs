using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Windows.Media;
using HardwareMonitor.Core;
using Microsoft.Win32;

namespace HardwareMonitor.App;

/// <summary>
/// Options: <c>--replay file</c> plays a recording instead of reading this PC,
/// <c>--settings file</c> uses another settings file, <c>--tray</c> starts without the window,
/// <c>--autostart on|off</c> only changes whether the app starts with Windows, and needs admin rights.
/// </summary>
partial class App : Application
{
    public const string StartInTray = "--tray";
    readonly NotificationGate _gate = new();
    string _key = "";
    SingleInstance? _instance;
    SensorMonitor? _monitor;
    SnapshotFeed? _feed;
    TrayIcon? _tray;
    TrayPanel? _panel;
    LogSwitch? _log;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (Option(e.Args, "--autostart") is { } autostart)
        {
            Shutdown(Autostart.Apply(autostart == "on") ? 0 : 1);
            return;
        }
        string? replay = Option(e.Args, "--replay");
        string settingsPath = Path.GetFullPath(Option(e.Args, "--settings") ?? SettingsStore.DefaultPath);
        _key = $"{settingsPath}|{replay}";
        if (!Claim())
        {
            Shutdown();
            return;
        }

        // Drawing on the CPU costs no more here, saves about 45 MB of graphics driver,
        // and keeps the app from putting load on the GPU it measures.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var store = new SettingsStore(settingsPath);
        Settings settings = store.Load();

        Access access;
        SensorMonitor monitor;
        Func<DriverState> driver = Driver.Detect;
        if (replay is null)
        {
            access = new Access(IsElevated, driver() == DriverState.Ready);
            var source = new LiveSensorSource();
            var guard = new ProcessFanGuard(() => new ProcessStartInfo(Environment.ProcessPath!, [Program.GuardFans]));
            var journal = new FanJournal(Path.Combine(Path.GetDirectoryName(settingsPath)!, "fans.json"));
            monitor = new SensorMonitor(source, settings, fans: new FanControl(source, guard, journal));
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
        else
        {
            Recording recording = Recording.Load(replay);
            access = new Access(recording.Elevated, recording.PawnIoVersion is not null);
            driver = () => recording.PawnIoVersion is null ? DriverState.Missing : DriverState.Ready;
            var fans = new SimulatedFans(recording);
            monitor = new SensorMonitor(new ReplaySensorSource(recording), settings, fans: new FanControl(fans, fans, new FanJournal(null)));
            FillHistory(monitor.History, new ReplaySensorSource(recording));
        }
        _monitor = monitor;

        var preferences = new Preferences(monitor, store);
        var builder = new DashboardBuilder(monitor.History, access);
        SnapshotFeed feed = _feed = new SnapshotFeed(monitor, Dispatcher);
        LogSwitch log = _log = new LogSwitch(monitor, new SensorLog(SensorLog.DefaultFolder), Dispatcher);
        var window = new MainWindow(feed, builder, monitor.History, access, preferences, log, driver);
        if (replay is not null) window.Title += " (recording)";
        MainWindow = window;
        TrayPanel panel = _panel = new TrayPanel(window.Open);
        TrayIcon tray = _tray = new TrayIcon(preferences, log, panel, window.Open, Exit);

        void UpdateTray()
        {
            if (feed.Latest is not { } snapshot) return;
            TrayView view = builder.BuildTray(snapshot, preferences.Current, DateTimeOffset.UtcNow);
            tray.Update(view);
            panel.DataContext = view;
        }
        feed.Updated += UpdateTray;
        preferences.Changed += UpdateTray;
        log.Ended += (title, text, problem) => tray.Notify(title, text, problem);
        preferences.SaveFailed += reason => tray.Notify("Your change could not be saved", reason);

        // A fan that went back to automatic on its own would otherwise go unnoticed.
        var failed = new HashSet<string>();
        feed.Updated += () =>
        {
            if (feed.Latest is not { } snapshot) return;
            FanState[] problems = [.. snapshot.Fans.Where(f => f is { Mode: FanMode.Failed, Percent: not null })];
            failed.IntersectWith(problems.Select(f => f.Id));
            foreach (FanState fan in problems.Where(f => failed.Add(f.Id)))
                if (snapshot.Groups[DeviceGroup.Board].Readings.FirstOrDefault(r => r.Sensor.Id == FanControl.SpeedSensorOf(fan.Id)).Sensor is { } sensor)
                    tray.Notify($"The speed of {preferences.Current.NameOf(sensor)} was not kept", FanList.Words(fan));
        };

        // Read fast only while someone is looking.
        void UpdateMode() => monitor.Mode = window.IsShowing || panel.IsVisible ? PollMode.Window : PollMode.Tray;
        panel.IsVisibleChanged += (_, _) => UpdateMode();
        // The window leaves memory behind that the tray does not need. Give it back once the user is really done.
        var tidyUp = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        tidyUp.Tick += (_, _) =>
        {
            tidyUp.Stop();
            if (!window.IsShowing) GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        };
        window.ShowingChanged += () =>
        {
            UpdateMode();
            tidyUp.Stop();
            if (!window.IsShowing) tidyUp.Start();
            if (window.IsVisible || window.Exiting || preferences.Current.TrayExplained) return;
            tray.Notify("Still watching your hardware", "Hardware monitor stays in the tray. To end it, right-click its icon.", warning: false);
            preferences.Change(s => s with { TrayExplained = true });
        };

        monitor.AlertRaised += alert => Dispatcher.BeginInvoke(() =>
        {
            Settings now = preferences.Current;
            // The open window already says it.
            if (now.Notifications && !window.IsActive && _gate.Allows(alert, DateTimeOffset.UtcNow))
                tray.Notify(AlertText.Headline(alert, now), AlertText.Detail(alert, now));
        });

        if (e.Args.Contains(StartInTray)) UpdateMode();
        else window.Show();
        monitor.Start();
    }

    /// <summary>The board forgets the speeds during sleep, and nobody watches the fans meanwhile.</summary>
    void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) _monitor?.Suspend();
        else if (e.Mode == PowerModes.Resume) _monitor?.Resume();
    }

    bool Claim() => (_instance = SingleInstance.Claim(_key, () => Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.Open()))) is not null;

    /// <summary>A recording lasts seconds. Repeating it over the past hour gives the charts something to show.</summary>
    static void FillHistory(SensorHistory history, ReplaySensorSource source)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (DeviceGroup group in Enum.GetValues<DeviceGroup>())
            for (TimeSpan age = TimeSpan.FromHours(1); age > TimeSpan.Zero; age -= PollRates.Interval(group, PollMode.Window))
                history.Add(group, now - age, source.Read(group));
    }

    static string? Option(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    public static bool IsElevated
    {
        get
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Starts a copy with admin rights and ends this one, unless the user declines.</summary>
    public void RestartAsAdmin()
    {
        // Step aside first. Otherwise the new copy would find this one and end itself.
        _instance?.Dispose();
        _instance = null;
        try
        {
            // The same options again except for the tray, because the user is looking at the window.
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, Environment.GetCommandLineArgs().Skip(1).Where(a => a != StartInTray)) { UseShellExecute = true, Verb = "runas" });
            Exit();
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) // The user cancelled the prompt.
        {
            // If another copy was started during the prompt, that one stays.
            if (!Claim()) Exit();
        }
    }

    new void Exit()
    {
        if (MainWindow is MainWindow window) window.Exiting = true;
        if (_panel is not null) _panel.Exiting = true;
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        Exit();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _tray?.Dispose();
        _instance?.Dispose();
        _feed?.Dispose();
        _monitor?.Dispose();
        _log?.Dispose();
        // The window is gone by now. Reading the memory modules can take ten seconds and should not be cut off.
        _monitor?.Closed.Wait(TimeSpan.FromSeconds(20));
        base.OnExit(e);
    }
}
