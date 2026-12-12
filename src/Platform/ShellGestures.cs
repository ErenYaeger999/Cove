using System.Reflection;
using System.Runtime.InteropServices;

namespace Cove;

internal static class ShellGestures
{
    [DllImport("user32")] internal static extern bool GetCursorPos(out Point position);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);

    private static bool Down(Keys key) => GetAsyncKeyState((int)key) < 0;
    internal static bool Busy => Down(Keys.LButton) || Down(Keys.RButton) || Down(Keys.MButton) ||
        Down(Keys.XButton1) || Down(Keys.XButton2) || Down(Keys.ShiftKey) || Down(Keys.ControlKey) ||
        Down(Keys.Menu) || Down(Keys.LWin) || Down(Keys.RWin);

    // Let Explorer own the restore list and the window overview. Resolve on
    // demand so an Explorer restart does not leave a stale automation object.
    internal static bool ToggleDesktop() => Invoke("ToggleDesktop");
    internal static bool TaskView() => Invoke("WindowSwitcher");

    private static bool Invoke(string method)
    {
        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            if (shell == null) return false;
            shell.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, shell, null);
            return true;
        }
        catch (Exception e) when (e is COMException or TargetInvocationException or MissingMethodException
            or TypeLoadException or UnauthorizedAccessException or InvalidComObjectException) { return false; }
        finally
        {
            if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
        }
    }
}
