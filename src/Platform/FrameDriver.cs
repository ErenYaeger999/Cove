using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Cove;

// One clock for all displays on the UI thread. Only the compositor wait runs
// off-thread. Input can keep updating the next target while a frame is pending.
internal sealed class FrameDriver(Func<bool> needsFrame, Action<float> draw) : IDisposable
{
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("kernel32.dll")] private static extern nint GetCurrentThread();
    [StructLayout(LayoutKind.Sequential)]
    private struct Throttle { public uint Version, Mask, State; }
    [DllImport("kernel32.dll")]
    private static extern bool SetThreadInformation(nint thread, int kind, ref Throttle state, uint size);
    [ThreadStatic] private static List<FrameDriver>? displays;
    [ThreadStatic] private static bool waiting;
    [ThreadStatic] private static bool? eco;
    [ThreadStatic] private static bool? ecoAccepted;
    private long last;
    public bool? IdleEcoAccepted => ecoAccepted;
    public long Ticks { get; private set; }

    private static void Eco(bool enable)
    {
        if (eco == enable) return;
        var flags = new Throttle { Version = 1, Mask = enable ? 1u : 0, State = enable ? 1u : 0 };
        bool accepted = SetThreadInformation(GetCurrentThread(), 3, ref flags, 12);
        if (enable) ecoAccepted = accepted;
        eco = enable;
    }
    public void Start()
    {
        displays ??= [];
        if (displays.Count == 0) Application.Idle += OnIdle;
        displays.Add(this);
    }

    public void Dispose()
    {
        if (displays == null || !displays.Remove(this) || displays.Count != 0) return;
        Application.Idle -= OnIdle;
        Eco(false);
    }

    private bool Step(long now)
    {
        if (!needsFrame()) { last = 0; return false; }
        Eco(false);
        float dt = last == 0 ? 1f / 120 : (float)Stopwatch.GetElapsedTime(last, now).TotalSeconds;
        last = now;
        Ticks++;
        draw(Math.Min(.1f, dt));
        return true;
    }

    private static void OnIdle(object? sender, EventArgs e) => Request();

    internal static void Request()
    {
        if (waiting || displays == null || displays.Count == 0) return;
        Run(displays);
    }

    private static async void Run(List<FrameDriver> drivers)
    {
        waiting = true;
        try
        {
            while (drivers.Count != 0)
            {
                long now = Stopwatch.GetTimestamp();
                bool drew = false;
                foreach (var display in drivers) drew |= display.Step(now);
                if (!drew) { Eco(true); return; }
                // The UI thread has already submitted the frame. Never queue a
                // second pulse until this wait and the UI continuation finish.
                await Task.Run(static () =>
                {
                    if (DwmFlush() < 0) Thread.Sleep(15);
                });
            }
        }
        finally
        {
            waiting = false;
        }
    }
}
