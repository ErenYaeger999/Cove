using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Cove;

// Taskbar order and packaged pins can change without touching a .lnk file.
internal sealed class PinEvents : IDisposable
{
    private const string Taskband = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";
    private const uint LastSet = 0x4, ThreadAgnostic = 0x10000000;
    private readonly object gate = new();
    private readonly AutoResetEvent signal = new(false);
    private readonly RegistryKey? key;
    private RegisteredWaitHandle? wait;
    private Action? changed;

    [DllImport("advapi32", ExactSpelling = true)]
    private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool subtree,
        uint filter, SafeWaitHandle signal, bool asynchronous);

    internal PinEvents(Action changed)
    {
        lock (gate)
        {
            try
            {
                key = Registry.CurrentUser.OpenSubKey(Taskband, RegistryKeyPermissionCheck.ReadSubTree,
                    RegistryRights.Notify);
                if (!Arm()) { Dispose(); return; }
                this.changed = changed;
                wait = ThreadPool.UnsafeRegisterWaitForSingleObject(signal,
                    static (state, _) => ((PinEvents)state!).Notify(), this, Timeout.Infinite, false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Dispose(); // File-system notifications can still work independently.
            }
        }
    }

    private bool Arm() => key != null && RegNotifyChangeKeyValue(key.Handle, false,
        LastSet | ThreadAgnostic, signal.SafeWaitHandle, true) == 0;

    private void Notify()
    {
        lock (gate)
        {
            if (changed == null) return; // A queued callback can outlive Unregister.
            // Native notifications are one-shot. Rearm before requesting a background refresh.
            bool watching = Arm();
            try { changed(); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.GetType().Name); }
            finally { if (!watching) Dispose(); } // Deliver the final refresh if the key was deleted.
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            changed = null;
            wait?.Unregister(null);
            wait = null;
            key?.Dispose();
            signal.Dispose();
        }
    }
}
