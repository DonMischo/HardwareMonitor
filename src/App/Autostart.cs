using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;

namespace HardwareMonitor.App;

/// <summary>
/// Starts the app at login through a scheduled task, because only that gives it admin rights without a prompt every time.
/// The task may only point to a folder that needs admin rights to change. Otherwise any program could swap the app
/// for something else and would get admin rights at the next login.
/// </summary>
static class Autostart
{
    const string TaskName = "Hardware monitor";
    const int CreateOrUpdate = 6, InteractiveToken = 3;

    static string App => Environment.ProcessPath!;

    public static bool CanTurnOn => IsProtected(App, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));

    internal static bool IsProtected(string app, string programFiles) =>
        Path.GetFullPath(app).StartsWith(Path.TrimEndingDirectorySeparator(programFiles) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public static bool IsOn
    {
        get
        {
            try { return (bool)Folder().GetTask(TaskName).Enabled; }
            catch (Exception e) when (e is IOException or COMException or UnauthorizedAccessException) { return false; } // There is no such task.
        }
    }

    /// <summary>Changes it, and asks for admin rights if this copy has none. Null when the user declined.</summary>
    public static async Task<bool?> Switch(bool on)
    {
        if (HardwareMonitor.App.App.IsElevated) return Apply(on);
        try
        {
            using Process helper = Process.Start(new ProcessStartInfo(App, ["--autostart", on ? "on" : "off"]) { UseShellExecute = true, Verb = "runas" })!;
            await helper.WaitForExitAsync();
            return helper.ExitCode == 0;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return null; }
    }

    /// <summary>Needs admin rights.</summary>
    public static bool Apply(bool on)
    {
        try
        {
            if (!on)
            {
                if (IsOn) Folder().DeleteTask(TaskName, 0);
                return true;
            }
            if (!CanTurnOn) return false;
            using WindowsIdentity user = WindowsIdentity.GetCurrent();
            string sid = user.User!.Value;
            // The user may look at the task and start it, but only administrators may change what it runs.
            Folder().RegisterTask(TaskName, Definition(App, sid), CreateOrUpdate, null, null, InteractiveToken, $"O:BAG:BAD:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;{sid})");
            return true;
        }
        catch (Exception e) when (e is IOException or COMException or UnauthorizedAccessException) { return false; }
    }

    static dynamic Folder()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        service.Connect();
        return service.GetFolder("\\");
    }

    /// <summary>The defaults would end the app after three days, stop it on battery, and run it at low priority.</summary>
    internal static string Definition(string app, string sid) => $"""
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Description>Starts Hardware monitor in the tray. Turn it off in the menu of its icon.</Description></RegistrationInfo>
          <Triggers><LogonTrigger><UserId>{sid}</UserId></LogonTrigger></Triggers>
          <Principals><Principal id="User"><UserId>{sid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>5</Priority>
          </Settings>
          <Actions Context="User"><Exec><Command>{SecurityElement.Escape(app)}</Command><Arguments>{HardwareMonitor.App.App.StartInTray}</Arguments></Exec></Actions>
        </Task>
        """;
}
