using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Cove;

internal sealed record AppWindow(nint Handle, string Name, string? Executable, string? AppId, bool Active)
{
    internal uint OwnerProcess { get; init; }
}

internal static class RunningApps
{
    private const uint Owner = 4, Root = 2, RootOwner = 3, Cloaked = 14;
    private const uint Tool = 0x80, App = 0x40000, NoActivate = 0x08000000;
    private const int ExStyle = -20, Restore = 9;
    private delegate bool Visit(nint window, nint data);

    [DllImport("user32")] private static extern bool EnumWindows(Visit visit, nint data);
    [DllImport("user32")] private static extern bool EnumChildWindows(nint parent, Visit visit, nint data);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32")] private static extern uint GetWindowLongW(nint window, int index);
    [DllImport("user32")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32")] internal static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern nint GetLastActivePopup(nint window);
    [DllImport("user32")] private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder title, int capacity);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int size);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, uint size);
    [DllImport("kernel32")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);
    [DllImport("kernel32", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref uint length, StringBuilder id);

    private static string ClassName(nint window)
    {
        var text = new StringBuilder(256);
        return GetClassName(window, text, text.Capacity) > 0 ? text.ToString() : "";
    }

    private static bool Visible(nint window) => IsWindowVisible(window)
        && (DwmGetWindowAttribute(window, Cloaked, out int flags, sizeof(int)) != 0 || flags == 0);

    private static bool Candidate(nint window, out uint pid)
    {
        GetWindowThreadProcessId(window, out pid);
        if (pid == 0 || pid == Environment.ProcessId || !IsWindowVisible(window) || GetAncestor(window, Root) != window)
            return false;
        uint style = GetWindowLongW(window, ExStyle);
        if ((style & (Tool | NoActivate)) != 0) return false;
        // Only check whether a caption exists. Never fetch a document, chat or tab title.
        if ((style & App) == 0 && (GetWindow(window, Owner) != 0 || GetWindowTextLengthW(window) == 0)) return false;
        return Visible(window);
    }

    internal static (string? Path, string? Id) Identity(uint pid)
    {
        using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process.IsInvalid) return default;
        uint size = 1024;
        var path = new StringBuilder((int)size);
        string? exe = QueryFullProcessImageName(process, 0, path, ref size) ? path.ToString() : null;
        size = 256;
        var id = new StringBuilder((int)size);
        return (exe, GetApplicationUserModelId(process, ref size, id) == 0 && id.Length > 0 ? id.ToString() : null);
    }

    private static string? Name(string? path, string cls)
    {
        string? stem = Path.GetFileNameWithoutExtension(path);
        return stem?.ToLowerInvariant() switch
        {
            "shellexperiencehost" or "shellhost" or "startmenuexperiencehost" or "searchhost" or
            "searchapp" or "textinputhost" or "lockapp" or "widgets" or "dwm" => null,
            "explorer" => cls is "CabinetWClass" or "ExploreWClass" ? "文件资源管理器" : null,
            "msedge" => "Microsoft Edge",
            "chrome" => "Chrome",
            "firefox" => "Firefox",
            "windowsterminal" => "终端",
            "cmd" => "命令提示符",
            "pwsh" or "powershell" => "PowerShell",
            "systemsettings" => "设置",
            "notepad" => "记事本",
            "mspaint" => "画图",
            "calculatorapp" or "calc" => "计算器",
            "taskmgr" => "任务管理器",
            "code" => "VS Code",
            "devenv" => "Visual Studio",
            "winword" => "Word",
            "powerpnt" => "PowerPoint",
            "wechat" or "weixin" => "微信",
            "applicationframehost" or "" or null => "应用",
            _ => stem!.Length > 24 ? stem[..23] + "…" : stem
        };
    }

    // Keep one entry per switchable window. The caller can group by AppId or executable.
    internal static IReadOnlyList<AppWindow> Read()
    {
        var results = new List<AppWindow>();
        var identities = new Dictionary<uint, (string? Path, string? Id)>();
        nint shell = GetShellWindow(), active = GetForegroundWindow(), owner = GetAncestor(active, RootOwner);
        EnumWindows((window, _) =>
        {
            if (window == shell || !Candidate(window, out uint pid)) return true;
            uint ownerProcess = pid;
            var cls = ClassName(window);
            if (cls is "" or "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
                "NotifyIconOverflowWindow" or "MultitaskingViewFrame" or "XamlExplorerHostIslandWindow") return true;
            // Older packaged apps put their actual process behind ApplicationFrameHost.
            if (cls == "ApplicationFrameWindow")
            {
                EnumChildWindows(window, (child, data) =>
                {
                    if (ClassName(child) != "Windows.UI.Core.CoreWindow") return true;
                    GetWindowThreadProcessId(child, out uint actual);
                    if (actual == 0 || actual == pid) return true;
                    pid = actual;
                    return false;
                }, 0);
            }
            if (!identities.TryGetValue(pid, out var identity)) identities[pid] = identity = Identity(pid);
            var name = Name(identity.Path, cls);
            if (name != null) results.Add(new(window, name, identity.Path, TaskbarPins.WindowId(window) ?? identity.Id,
                window == active || window == owner)
            { OwnerProcess = ownerProcess });
            return true;
        }, 0);
        return results;
    }

    internal static nint ForegroundRoot => GetAncestor(GetForegroundWindow(), RootOwner);

    internal static bool Matches(AppWindow window) =>
        Candidate(window.Handle, out uint pid) && pid == window.OwnerProcess && window.Handle != GetShellWindow();

    internal static string Caption(AppWindow window)
    {
        if (!Matches(window)) return "";
        var text = new StringBuilder(128);
        return GetWindowText(window.Handle, text, text.Capacity) > 0 ? text.ToString().Trim() : "";
    }

    internal static bool Minimize(AppWindow window) => Matches(window) && IsWindowEnabled(window.Handle) &&
        !IsIconic(window.Handle) && ShowWindowAsync(window.Handle, 6); // SW_MINIMIZE

    [DllImport("user32")] private static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

    internal static bool RequestClose(AppWindow window) => Matches(window) && IsWindowEnabled(window.Handle) &&
        PostMessageW(window.Handle, 0x10, 0, 0); // WM_CLOSE leaves save prompts to the application.

    internal static bool Activate(nint handle)
    {
        if (!Candidate(handle, out _) || handle == GetShellWindow()) return false;
        if (IsIconic(handle) && !ShowWindowAsync(handle, Restore)) return false;
        if (!IsWindowEnabled(handle))
        {
            nint popup = GetLastActivePopup(handle);
            if (!Visible(popup) || !IsWindowEnabled(popup)) return false;
            handle = popup;
        }
        // Windows may decline foreground activation. Do not force input focus.
        return SetForegroundWindow(handle);
    }

    [DllImport("user32")]
    private static extern nint SendMessageTimeoutW(nint window, uint message,
        nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [DllImport("user32")] private static extern nint GetClassLongPtrW(nint window, int index);
    [DllImport("user32")] private static extern nint CopyIcon(nint icon);
    [DllImport("user32")] private static extern bool DestroyIcon(nint icon);

    internal static Bitmap? Icon(nint handle, int pixels)
    {
        if (pixels < 1 || !Candidate(handle, out _)) return null;
        const uint GetIcon = 0x007f, BlockAbortHungExit = 0x23;
        nint dpi = Math.Max(96, pixels * 3);
        bool responded = SendMessageTimeoutW(handle, GetIcon, 1, dpi, BlockAbortHungExit, 40, out var shared) != 0;
        if (!responded || shared == 0) shared = GetClassLongPtrW(handle, -14); // GCLP_HICON
        if (shared == 0 && responded &&
            SendMessageTimeoutW(handle, GetIcon, 2, dpi, BlockAbortHungExit, 25, out shared) == 0) shared = 0;
        if (shared == 0) shared = GetClassLongPtrW(handle, -34);
        if (shared == 0) return null;
        nint copy = CopyIcon(shared);
        if (copy == 0) return null;
        try
        {
            using var icon = System.Drawing.Icon.FromHandle(copy);
            using var source = icon.ToBitmap();
            var bitmap = new Bitmap(pixels, pixels, PixelFormat.Format32bppPArgb);
            try
            {
                using var g = Graphics.FromImage(bitmap);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(source, 0, 0, pixels, pixels);
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
        finally { DestroyIcon(copy); } // The window owns the original HICON.
    }
}

// Construct and dispose on the same message-loop thread. The owner debounces refreshes.
internal sealed class WindowEvents : IDisposable
{
    private const uint Foreground = 3, MinimizeStart = 0x16, MinimizeEnd = 0x17;
    private const uint Create = 0x8000, Destroy = 0x8001, Hide = 0x8003, Cloak = 0x8017, Uncloak = 0x8018;
    private delegate void Handler(nint hook, uint kind, nint window, int obj, int child, uint thread, uint time);
    [DllImport("user32")]
    private static extern nint SetWinEventHook(uint first, uint last, nint module,
        Handler handler, uint process, uint thread, uint flags);
    [DllImport("user32")] private static extern bool UnhookWinEvent(nint hook);

    private readonly Handler handler;
    private readonly nint[] hooks;
    private bool disposed;

    internal WindowEvents(Action changed)
    {
        handler = (_, kind, window, obj, child, _, _) =>
        {
            if (disposed || window == 0 || obj != 0 || child != 0) return;
            // A destroyed HWND may no longer be queryable.
            if (kind != Destroy && RunningApps.GetAncestor(window, 2) != window) return;
            changed();
        };
        nint Watch(uint first, uint last, uint flags = 2) => SetWinEventHook(first, last, 0, handler, 0, 0, flags);
        // Out-of-context. Skip our own objects, but update the indicator on return to Cove.
        hooks = [Watch(Foreground, Foreground, 0), Watch(MinimizeStart, MinimizeEnd),
                 Watch(Create, Hide), Watch(Cloak, Uncloak)];
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (nint hook in hooks)
            if (hook != 0) UnhookWinEvent(hook);
        GC.KeepAlive(handler);
    }
}
