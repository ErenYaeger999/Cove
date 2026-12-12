namespace Cove;

// Pure checks only. Never register a device or send input during --test.
internal static class DesktopClickChecks
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Desktop click: " + label);
    }

    internal static void Run()
    {
        Check(DesktopClick.IsDesktop("SysListView32", "SHELLDLL_DefView", "WorkerW") &&
            DesktopClick.IsDesktop("SysListView32", "SHELLDLL_DefView", "Progman"), "Explorer desktop");
        Check(!DesktopClick.IsDesktop("SysListView32", "SHELLDLL_DefView", "CabinetWClass") &&
            !DesktopClick.IsDesktop("Edit", "SysListView32", "WorkerW") &&
            !DesktopClick.IsDesktop("SysListView32", "Other", "Progman"), "folder, label edit or app");
        Check(DesktopClick.IsDesktop("SHELLDLL_DefView", "SHELLDLL_DefView", "WorkerW", true) &&
            DesktopClick.IsDesktop("Progman", "SHELLDLL_DefView", "Progman", true) &&
            !DesktopClick.IsDesktop("WorkerW", "SHELLDLL_DefView", "WorkerW") &&
            !DesktopClick.IsDesktop("Other", "SHELLDLL_DefView", "WorkerW", true), "hidden desktop icons");
        Check(DesktopClick.Current(12, 8, 8, 7) && DesktopClick.Current(12, 8, 7, 7) &&
            !DesktopClick.Current(15, 8, 9, 7) && !DesktopClick.Current(20, 8, 0, 7) &&
            !DesktopClick.Current(900, 8, 8, 7), "lost focus or stale result");
        Check(DesktopClick.IsBackground(0, (int)AccessibleRole.List) &&
            !DesktopClick.IsBackground(1, (int)AccessibleRole.List) &&
            !DesktopClick.IsBackground(0, (int)AccessibleRole.ListItem) &&
            !DesktopClick.IsBackground(null, null), "exclude icons, labels and unknown results");

        int Button(ushort flags, bool swapped = false, bool chord = false) =>
            DesktopClick.Gesture.Button(flags, swapped, chord);
        Check(Button(1) == 1 && Button(2) == 2 && Button(4, true) == 1 && Button(8, true) == 2,
            "respect primary button");
        Check(Button(4) == 0 && Button(16) == 0 && Button(0x400) == 0 && Button(5) == 0 &&
            Button(1, true) == 0 && Button(1, chord: true) == 0 && Button(2, chord: true) == 0,
            "secondary, middle, wheel, chord or modifier");

        var gesture = new DesktopClick.Gesture();
        var point = new Point(-1240, 270);
        var near = point + new Size(1, -1);
        var far = point + new Size(25, 0);
        void Start(uint time, nint list = 42) => gesture.Start(point, list, time, new(4, 4), new(4, 4), 500);
        Check(gesture.Finish(point, 42) == null, "orphan release");
        Start(10, 0);
        Check(!gesture.Tracking && gesture.Finish(point, 42) == null, "press outside desktop");
        Start(20);
        Check(gesture.Finish(point, 43) == null, "Explorer changed on release");
        Start(30);
        gesture.Move(far);
        gesture.Move(point);
        Check(gesture.Finish(point, 42) == null, "rubber band returned to origin");
        Start(40);
        Check(gesture.Finish(far, 42) == null, "drag with coalesced moves");
        Start(50);
        gesture.Reset();
        Check(gesture.Finish(point, 42) == null, "cancelled by another button");
        Start(100);
        gesture.Move(near);
        Check(gesture.Finish(near, 42) == new DesktopClick.Click(42, point, near), "negative screen and slight jitter");
        Start(300);
        Check(gesture.Finish(point, 42) == null, "double click toggled twice");
        Start(700);
        Check(gesture.Finish(point, 42) != null, "later click suppressed");
        Start(uint.MaxValue - 50);
        Check(gesture.Finish(point, 42) != null, "click before tick wrap");
        Start(20);
        Check(gesture.Finish(point, 42) == null, "double click across tick wrap");
    }
}
