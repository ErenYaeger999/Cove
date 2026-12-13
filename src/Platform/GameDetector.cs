using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Cove;

// One candidate per display. Only inspect the visible application, never
// every process in the background. This also keeps the second monitor usable.
internal sealed class GameDetector
{
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, StringBuilder name, int count);
    [DllImport("shell32")] private static extern int SHQueryUserNotificationState(out int state);

    private nint window;
    private uint process;
    private string? path;
    private string className = "";
    private long refreshIdentity;

    // Shared by all views on the desktop UI thread. Read the optional Game
    // Bar catalog off that thread. Never write it or persist a copy of it.
    private static HashSet<string> known = new(StringComparer.OrdinalIgnoreCase);
    private static Task<HashSet<string>>? reading;
    private static long refreshCatalog;
    private static bool catalogDirty = true;

    private static HashSet<string> ReadGames()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
            if (root == null) return paths;
            foreach (var name in root.GetSubKeyNames())
            {
                using var item = root.OpenSubKey(name);
                if (item?.GetValue("MatchedExeFullPath") is string file && Path.IsPathFullyQualified(file))
                    paths.Add(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { /* Some Windows installations don't expose a complete catalog. */ }
        return paths;
    }

    internal static bool Matches(string? path, string className, bool registered, bool fullscreen,
        bool foreground, bool exclusive)
    {
        if (!foreground && !fullscreen) return false;
        string? exe = Path.GetFileName(path)?.ToLowerInvariant();
        // Game Bar records both the League lobby and the actual match. The
        // window class also works when Windows withholds the process path.
        if (className.Equals("RCLIENT", StringComparison.OrdinalIgnoreCase) ||
            exe is "leagueclient.exe" or "leagueclientux.exe" or
                "leagueclientuxrender.exe" or "riotclientservices.exe" or "riotclientux.exe" or
                "riotclientuxrender.exe" or "wegame.exe") return false;
        if (registered || className == "RiotWindowClass") return true;
        // Don't mistake an ordinary maximized app, browser F11 or a video
        // player for a game. The system's exclusive D3D state is machine-wide.
        if (!fullscreen) return false;
        if (foreground && exclusive) return true;
        if (className is "UnityWndClass" or "UnrealWindow") return true;
        // SDL games and emulator render windows often use borderless presentation
        // without either Game Bar registration or an exclusive Direct3D signal.
        // Only match the full-screen surface, never a windowed launcher.
        if (className.Equals("SDL_app", StringComparison.OrdinalIgnoreCase) &&
            exe is not ("ffplay.exe" or "scrcpy.exe")) return true;
        if (exe is "ryujinx.exe" or "yuzu.exe" or "suyu.exe" or "cemu.exe" or "dolphin.exe" or
            "retroarch.exe" or "rpcs3.exe" or "pcsx2-qt.exe" or "duckstation-qt-x64-release.exe" or
            "ppssppwindows64.exe") return true;
        return path != null && (path.EndsWith("-Win64-Shipping.exe", StringComparison.OrdinalIgnoreCase) ||
            path.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) ||
            path.Contains(@"\XboxGames\", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool KeepFullscreenGame(DesktopVisibility previous, bool fullscreen, bool sameWindow) =>
        previous is { Game: true, FullScreen: true } && fullscreen && sameWindow;

    internal bool IsGame(nint hwnd, Rectangle display, bool fullscreen, bool foreground, DesktopVisibility previous)
    {
        if (!foreground && !fullscreen) return false;
        long now = Environment.TickCount64;
        if (reading is { IsCompleted: true } finished)
        {
            if (finished.IsCompletedSuccessfully) known = finished.Result;
            reading = null;
        }
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == Environment.ProcessId) return false;
        bool changed = window != hwnd || process != pid;
        // An exclusive signal can disappear when an overlay or another
        // monitor takes focus. Never transfer that signal to another window.
        if (KeepFullscreenGame(previous, fullscreen, !changed)) return true;
        if (changed || now >= refreshIdentity)
        {
            window = hwnd;
            process = pid;
            path = RunningApps.Identity(pid).Path;
            var buffer = new StringBuilder(128);
            className = GetClassName(hwnd, buffer, buffer.Capacity) > 0 ? buffer.ToString() : "";
            refreshIdentity = now + 30000;
            // A game can be registered after its first window appears.
            if (changed && path != null && !known.Contains(path)) catalogDirty = true;
        }
        if (catalogDirty && reading == null && now >= refreshCatalog)
        {
            catalogDirty = false;
            refreshCatalog = now + 30000;
            reading = Task.Run(ReadGames);
        }
        bool registered = path != null && known.Contains(path);
        // QUNS_RUNNING_D3D_FULL_SCREEN. Only attribute the signal to a
        // foreground window that actually covers this monitor.
        bool exclusive = !registered && foreground && fullscreen &&
            SHQueryUserNotificationState(out int state) == 0 && state == 3;
        if (!Matches(path, className, registered, fullscreen, foreground, exclusive)) return false;
        // A window straddling two monitors belongs to the one with most of it.
        return fullscreen || Screen.FromHandle(hwnd).Bounds == display;
    }
}
