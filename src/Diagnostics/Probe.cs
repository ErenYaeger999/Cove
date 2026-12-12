using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Timer = System.Windows.Forms.Timer;

namespace Cove;

// An opt-in measurement runs the normal message pump and paint path, with a
// non-activating window outside the virtual desktop. No synthesized OS input.
internal sealed partial class PreviewWindow
{
    private readonly string? probe;
    private readonly Timer? probeTimer;
    private readonly Stopwatch elapsed = new();
    private bool sweep;
    private Bitmap? canvas;
    private Graphics? surface;
    private readonly List<double> intervals = [];
    private readonly List<double> openings = [], costs = [];
    private Timer? toggleTimer;
    private long openedAt;
    private static double? P95(List<double> samples)
    {
        if (samples.Count == 0) return null;
        var sorted = samples.Order().ToArray();
        return sorted[(int)Math.Ceiling(.95 * sorted.Length) - 1];
    }
    private long previousTick;
    protected override bool ShowWithoutActivation => probe != null || IsDesktop;

    internal PreviewWindow(string mode, int seconds, string report) : this()
    {
        probe = mode;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(SystemInformation.VirtualScreen.Left - 2200, SystemInformation.VirtualScreen.Top - 1600);
        probeTimer = new Timer { Interval = seconds * 1000 };
        probeTimer.Tick += (_, _) =>
        {
            probeTimer.Stop();
            toggleTimer?.Stop();
            sweep = false;
            elapsed.Stop();
            File.WriteAllText(report, JsonSerializer.Serialize(new
            {
                Mode = probe,
                Seconds = elapsed.Elapsed.TotalSeconds,
                Width = scene.Wall.Width,
                Height = scene.Wall.Height,
                scene.Scale,
                scene.Fallback,
                scene.Frames,
                Pins = scene.Apps.Count(a => a.Pin != null),
                Windows = scene.Apps.Sum(a => a.Windows.Count),
                Groups = scene.Apps.Length,
                scene.ResolvedIcons,
                AudioAvailable = scene.Status.VolumePercent.HasValue,
                ShellUpdates = shellUpdates,
                driver.Ticks,
                driver.IdleEcoAccepted,
                FrameIntervalP95Ms = P95(intervals),
                OpenCount = openings.Count,
                FirstOpenMs = openings.Count > 0 ? openings[0] : (double?)null,
                OpenP95Ms = P95(openings),
                DrawP95Ms = P95(costs),
                LongIntervals = intervals.Count(ms => ms > 16.67),
                Intervals = intervals.Count,
                AnimationHz = driver.Ticks / elapsed.Elapsed.TotalSeconds
            }));
            Close();
        };
    }

    private void BeginProbe()
    {
        if (probe == null) return;
        // Windows can discard WM_PAINT for a fully occluded HWND. Always
        // rasterize to a backing surface so a frame count represents work.
        canvas = new Bitmap(ClientSize.Width, ClientSize.Height, Glass.Argb);
        surface = Graphics.FromImage(canvas);
        scene.Paint(surface, ClientRectangle);
        sweep = probe == "sweep";
        elapsed.Start();
        probeTimer!.Start();
        if (probe == "popup")
        {
            toggleTimer = new Timer { Interval = 430 };
            toggleTimer.Tick += (_, _) =>
            {
                previousTick = 0;
                openedAt = scene.HasPanel ? 0 : Stopwatch.GetTimestamp();
                scene.Act(Command.Icons + 7);
            };
            toggleTimer.Start();
        }
    }

    private void RecordPopupFrame(long start)
    {
        long end = Stopwatch.GetTimestamp();
        if (previousTick != 0) intervals.Add(Stopwatch.GetElapsedTime(previousTick, start).TotalMilliseconds);
        previousTick = start;
        costs.Add(Stopwatch.GetElapsedTime(start, end).TotalMilliseconds);
        if (openedAt == 0) return;
        openings.Add(Stopwatch.GetElapsedTime(openedAt, end).TotalMilliseconds);
        openedAt = 0;
    }

    private void Sweep()
    {
        var state = scene.State;
        long now = Stopwatch.GetTimestamp();
        if (previousTick != 0) intervals.Add(Stopwatch.GetElapsedTime(previousTick, now).TotalMilliseconds);
        previousTick = now;
        float x = state.Width / 2 + 270 * state.Density * (float)Math.Sin(elapsed.Elapsed.TotalSeconds * Math.PI);
        state.PointTo(state.IndexAt(x, state.DockY), x);
        scene.MoveLight(new Point((int)(x * scene.Scale), (int)(state.DockY * scene.Scale)));
    }
}
