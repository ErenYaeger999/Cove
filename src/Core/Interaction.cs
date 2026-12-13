namespace Cove;

// Positions and velocities use DIPs and seconds. This is an analytic critically
// damped spring. Retargeting doesn't reset velocity; a settled channel stops.
internal sealed class Spring(float initial = 0)
{
    public float Value { get; private set; } = initial;
    public float Target { get; set; } = initial;
    private float velocity;
    public bool Moving => Value != Target || velocity != 0;

    public void Snap()
    {
        Value = Target;
        velocity = 0;
    }

    public void Advance(float dt, float speed, float tolerance = .001f)
    {
        if (!Moving) return;
        float delta = Value - Target;
        float temp = (velocity + speed * delta) * dt;
        float rest = MathF.Exp(-speed * dt);
        Value = Target + (delta + temp) * rest;
        velocity = (velocity - speed * temp) * rest;
        if (Math.Abs(Value - Target) < tolerance && Math.Abs(velocity) < tolerance * speed) Snap();
    }
}

// A short bounded translation and fade. Reversing mid-flight starts at the
// current position; the duration scales with the remaining distance.
internal sealed class PanelMotion
{
    private float from, elapsed, duration, target;
    public float Value { get; private set; }
    public float Target
    {
        get => target;
        set
        {
            if (target == value) return;
            target = value;
            from = Value;
            elapsed = 0;
            duration = (value > from ? .195f : .145f) * MathF.Sqrt(Math.Abs(value - from));
        }
    }
    public bool Moving => Value != Target;
    public void Snap() => Value = Target;
    public void Advance(float dt)
    {
        if (!Moving) return;
        elapsed += dt;
        if (elapsed >= duration) { Snap(); return; }
        float u = 1 - elapsed / duration;
        Value = Target + (from - Target) * u * u * u;
    }
}

internal enum Finish { Clear, Frost, Solid }
internal enum Pane { None, About, Appearance, Wallpaper, MoreApps, Calendar, Info, Controls, Desktop, Tray, Updates, Gestures }
internal enum Command
{
    None, Close, About, Settings, Appearance, Wallpaper, Open, Follow, Personalize,
    Clear, Frost, Solid, Small, Medium, Large, Zoom, Animate, MenuBar,
    Input, Power, Volume, Network, Clock, Media, SystemInput, SystemPower, SystemVolume, SystemNetwork,
    Quiet, Louder, Mute, Previous, Next, More, Bin, Desktop, DesktopMode, DockAutoHide, AllScreens,
    StartOnLogin, TaskbarHide, Exit, Tray, TrayPrevious, TrayNext,
    Updates, AutoCheck, CheckNow, OpenRelease, Gestures, ClickToShowDesktop, TaskViewHotCorner, DockPower,
    Icons = 100, TrayIcon = 200, TrayPin = 400, App = 1000
}

internal sealed class Interaction
{
    public static readonly string[] Labels =
        ["电源与锁屏", "文件", "浏览器", "照片", "音乐", "终端", "日历", "设置", "回收站"];
    public int Count { get; private set; } = 9;
    public int SettingsIndex => Count - 2;
    public int MaxSlots => Math.Max(6, (int)(((Width - 54) / .72f - 56) / 64));
    public void SetCount(int count)
    {
        if (Count == count) return;
        Count = count;
        if (Panel is Pane.Appearance or Pane.Wallpaper or Pane.Desktop or Pane.Gestures or Pane.Updates) Selected = SettingsIndex;
        if (Panel == Pane.MoreApps) Selected = Count - 3;
        Leave();
        Strength.Snap();
    }
    public float Width { get; private set; }
    public float Height { get; private set; }
    public Finish Material = Finish.Clear;
    public int SizeMode = 1;
    public bool Zoom = true, Animate = true, MenuBar = true;
    private const float DockGap = 6, DockHeight = 76;
    private static float MaxDensity(int sizeMode) => sizeMode switch { 0 => .87f, 2 => 1.13f, _ => 1f };
    // Reserve the tallest resting Dock for this size, plus a 4 DIP clearance.
    // Adding windows may compress its icons but must not move maximized windows.
    internal static float ReservedDockHeight(int sizeMode) => DockGap + DockHeight * MaxDensity(sizeMode) + 4;
    public float Density => Math.Min((Width - 54) / (64 * Count + 56), MaxDensity(SizeMode));
    public int Hover { get; private set; } = -1;
    private bool pointerTracking;
    public bool Tracking => pointerTracking || Hover >= 0;
    public int Selected { get; private set; } = -1;
    public Pane Panel { get; private set; }
    public readonly PanelMotion Reveal = new();
    public readonly Spring Strength = new();
    public readonly Spring Focus = new();
    public bool Moving => Strength.Moving || Focus.Moving || Reveal.Moving;
    public float Pitch => 64 * Density;
    public float DockY => Height - DockGap - DockHeight * Density / 2;
    public RectangleF Dock => new(Width / 2 - (32 * Count + 28) * Density, Height - DockGap - DockHeight * Density,
        (64 * Count + 56) * Density, DockHeight * Density);
    public float Center(int i) => Width / 2 + ((i - (Count - 1) * .5f) * 64 + (i == 0 ? -14 : i == Count - 1 ? 14 : 0)) * Density;

    public void Layout(float width, float height)
    {
        Width = width;
        Height = height;
        Leave();
        Strength.Snap();
        Reveal.Snap();
        Advance(0);
    }

    private bool InDock(float x, float y)
    {
        var area = Dock;
        float top = Tracking ? area.Top - 20 * Density : area.Top;
        return y >= top && y <= area.Bottom && x >= area.Left && x <= area.Right;
    }

    private int SlotAt(float x)
    {
        float half = Pitch / 2;
        for (int i = 0; i < Count; i++)
            if (MathF.Abs(x - Center(i)) <= half) return i;
        return -1;
    }

    public int IndexAt(float x, float y) => InDock(x, y) ? SlotAt(x) : -1;

    public void TrackPointer(float x, float y)
    {
        if (!InDock(x, y)) { Leave(); return; }
        int index = SlotAt(x);
        // Keep magnification and the raised hit area across separators.
        // The gap itself never receives a click or a label.
        if (index < 0 && (!Zoom || !Tracking || x < Center(0) || x > Center(Count - 1)))
        {
            Leave();
            return;
        }
        pointerTracking = true;
        Aim(index, x);
    }

    public void PointTo(int index, float x)
    {
        if (index < 0) { Leave(); return; }
        pointerTracking = false;
        Aim(index, x);
    }

    private void Aim(int index, float x)
    {
        Hover = index;
        Focus.Target = Zoom ? Math.Clamp(x, Center(0), Center(Count - 1)) : Center(index);
        if (Strength.Value < .01f || !Zoom) Focus.Snap();
        Strength.Target = Zoom ? 1 : 0;
    }

    public void Leave()
    {
        pointerTracking = false;
        Hover = -1;
        Strength.Target = 0;
        Focus.Target = Focus.Value;
        Focus.Snap();
    }

    // Stretch a single continuous axis; both adjacent tiles share one edge.
    // Hit testing stays on the input grid, independent of the changing scale.
    private float Warp(float x)
    {
        float d = x - Focus.Value;
        return x + .40f * Strength.Value * d * MathF.Exp(-.5f * d * d / (Pitch * Pitch));
    }
    public RectangleF Tile(int index)
    {
        float x = Center(index);
        float l = Warp(x - Pitch / 2), r = Warp(x + Pitch / 2);
        float factor = Math.Max(.91f, (r - l) / Pitch);
        float side = 49 * Density * factor;
        return new((r + l - side) / 2, DockY - 1.2f * Density - side / 2 - 46 * Density * Math.Max(0, factor - 1), side, side);
    }

    public void Show(Pane pane, int index = -1)
    {
        if (pane == Pane.None || (Panel == pane && Selected == index && Reveal.Target == 1))
        {
            Reveal.Target = 0;
        }
        else
        {
            Panel = pane;
            Selected = index;
            Reveal.Target = 1;
        }
        if (!Animate) Advance(0);
    }

    public void Advance(float dt)
    {
        if (Animate)
        {
            Strength.Advance(dt, Strength.Target == 1 ? 40 : 30);
            Focus.Advance(dt, pointerTracking ? 132 : 58, .04f);
            Reveal.Advance(dt);
        }
        else
        {
            Strength.Snap();
            Focus.Snap();
            Reveal.Snap();
        }
        if (!Reveal.Moving && Reveal.Value == 0) { Panel = Pane.None; Selected = -1; }
    }
}
