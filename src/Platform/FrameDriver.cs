using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Cove;

// WinForms waits on its native queue when we return from Idle. An active
// transition owns the frame clock only until input arrives or motion settles.
internal sealed class FrameDriver(Func<bool> needsFrame, Action<float> draw) : IDisposable
{
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
    private static extern bool Peek(out NativeMessage message, nint handle, uint min, uint max, uint remove);
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public nint Hwnd; public uint Id; public nuint W; public nint L;
        public uint Time; public Point Position; public uint Private;
    }
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("kernel32.dll")] private static extern nint GetCurrentThread();
    [StructLayout(LayoutKind.Sequential)]
    private struct Throttle { public uint Version, Mask, State; }
    [DllImport("kernel32.dll")]
    private static extern bool SetThreadInformation(nint thread, int kind, ref Throttle state, uint size);
    private bool? eco;
    private long last;
    public bool? IdleEcoAccepted { get; private set; }
    public long Ticks { get; private set; }

    private void Eco(bool enable)
    {
        if (eco == enable) return;
        var flags = new Throttle { Version = 1, Mask = enable ? 1u : 0, State = enable ? 1u : 0 };
        bool accepted = SetThreadInformation(GetCurrentThread(), 3, ref flags, 12);
        if (enable) IdleEcoAccepted = accepted;
        eco = enable;
    }
    public void Start() => Application.Idle += OnIdle;
    public void Dispose() { Application.Idle -= OnIdle; Eco(false); }

    private void OnIdle(object? sender, EventArgs e)
    {
        while (needsFrame() && !Peek(out _, 0, 0, 0, 0))
        {
            Eco(false);
            long now = Stopwatch.GetTimestamp();
            float dt = last == 0 ? 1f / 120 : (float)Stopwatch.GetElapsedTime(last, now).TotalSeconds;
            last = now;
            Ticks++;
            draw(Math.Min(.1f, dt));
            if (needsFrame() && DwmFlush() < 0) Thread.Sleep(15);
        }
        if (!needsFrame()) { last = 0; Eco(true); }
    }
}
