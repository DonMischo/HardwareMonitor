using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace HardwareMonitor.App;

/// <summary>
/// Allows one copy per settings file, because two would overwrite each other's changes.
/// A second copy asks the first to show its window and then ends.
/// </summary>
sealed partial class SingleInstance : IDisposable
{
    readonly EventWaitHandle _show;
    readonly RegisteredWaitHandle _wait;

    SingleInstance(EventWaitHandle show, Action onShow)
    {
        _show = show;
        _wait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <param name="onShow">Runs on another thread each time a second copy is started.</param>
    /// <returns>Null when another copy is running. It has then been asked to show itself.</returns>
    public static SingleInstance? Claim(string key, Action onShow)
    {
        string name = $@"Local\HardwareMonitor-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToUpperInvariant())))[..16]}";
        // Without this, a copy started normally could not reach one that runs as admin.
        var access = new EventWaitHandleSecurity();
        using (WindowsIdentity user = WindowsIdentity.GetCurrent())
            access.AddAccessRule(new EventWaitHandleAccessRule(user.User!, EventWaitHandleRights.FullControl, AccessControlType.Allow));

        EventWaitHandle show = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out bool first, access);
        if (first) return new SingleInstance(show, onShow);
        AllowSetForegroundWindow(-1); // Any process. Only the one the user last used may hand the foreground on.
        show.Set();
        show.Dispose();
        return null;
    }

    public void Dispose()
    {
        _wait.Unregister(null);
        _show.Dispose();
    }

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);
}
