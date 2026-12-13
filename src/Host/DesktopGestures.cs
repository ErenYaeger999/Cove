using System.ComponentModel;
using Timer = System.Windows.Forms.Timer;

namespace Cove;

internal sealed partial class DesktopSession
{
    private DesktopClick? desktopClick;
    private readonly HotCorner corner = new();
    private readonly Timer cornerTimer = new() { Interval = 70 };
    private long ignoreClicksUntil;
    private bool firstSample;

    private void SyncGestures()
    {
        if (options.Desktop && options.ClickToShowDesktop)
        {
            try { desktopClick ??= new DesktopClick(BlankClick, ClickBlocked); }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException)
            {
                options = options with { ClickToShowDesktop = false };
                Warning("暂时无法监听桌面点击，已关闭此手势。");
            }
        }
        else
        {
            desktopClick?.Dispose();
            desktopClick = null;
        }

        bool enabled = options.Desktop && options.TaskViewHotCorner;
        if (cornerTimer.Enabled == enabled) return;
        cornerTimer.Enabled = enabled;
        ResetCorner();
    }

    private void StopGestures()
    {
        desktopClick?.Dispose();
        desktopClick = null;
        cornerTimer.Stop();
    }

    private bool GesturesBlocked() => exiting || rebuilding || powerPending || !options.Desktop || menu.Visible ||
        windows.Count == 0 || windows.Exists(view => view.BlocksGestures);

    // Explorer can take focus before Raw Input delivers the click that
    // dismissed a Cove popup, particularly with animations disabled.
    internal void DismissingPanel() => ignoreClicksUntil = Environment.TickCount64 + 250;
    private bool ClickBlocked() => Environment.TickCount64 < ignoreClicksUntil || GesturesBlocked();

    private void BlankClick(Point point)
    {
        if (!options.ClickToShowDesktop || ClickBlocked() || ShellGestures.Busy) return;
        foreach (var screen in lastLayout)
        {
            if (!screen.Display.Contains(point)) continue;
            if (ShellGestures.ToggleDesktop() == false) Warning("Windows 暂时无法切换桌面显示。");
            break;
        }
    }

    private void ResetCorner()
    {
        corner.Reset();
        // Never open Task View just because Cove started or a monitor woke up.
        firstSample = true;
        if (cornerTimer.Enabled) CheckCorner();
    }

    private void CheckCorner()
    {
        if (!cornerTimer.Enabled) return;
        if (!ShellGestures.GetCursorPos(out var point))
        {
            corner.Reset();
            firstSample = true;
            return;
        }
        bool initial = firstSample;
        firstSample = false;
        long now = Environment.TickCount64;
        foreach (var screen in lastLayout)
        {
            var target = HotCorner.TopRight(screen.Display, screen.Dpi);
            if (!target.Contains(point)) continue;
            bool blocked = initial || GesturesBlocked() || ShellGestures.Busy;
            if (!corner.Sample(point, target, now, blocked)) return;
            if (windows.Exists(view => view.GameOn(screen.Display)) || DesktopVisibility.BlocksCorner(screen.Display)) return;
            if (ShellGestures.TaskView() == false) Warning("Windows 暂时无法打开任务视图。");
            return;
        }
        corner.Sample(point, default, now, false);
    }
}

internal sealed partial class PreviewWindow
{
    // Allow trying a gesture immediately after turning it on. Other panels
    // still consume a click outside to dismiss without hiding applications.
    internal static bool BlocksGesturePanel(Pane pane) => pane is not (Pane.None or Pane.Gestures);
    internal bool BlocksGestures => stopping || !Ready || inDialog || BlocksGesturePanel(scene.State.Panel) ||
        Capture || DockInteractionActive;
}
