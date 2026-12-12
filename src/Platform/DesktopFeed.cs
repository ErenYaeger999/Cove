using System.IO;

namespace Cove;

// One STA owns Shell calls. The UI thread owns bitmaps after delivery.
// Repeated requests during a refresh collapse into a single wake-up.
internal sealed class DesktopFeed : IDisposable
{
    private readonly AutoResetEvent wake = new(false);
    private readonly object gate = new();
    private readonly Action<DockApp[], Dictionary<string, Bitmap>> deliver;
    private bool stop, reread, reloadIcons;
    private Action? readRecent;
    private readonly FileSystemWatcher? watcher;
    private DockApp[] previous = [];
    private IReadOnlyList<AppLink> pins = [];

    internal DesktopFeed(Action<DockApp[], Dictionary<string, Bitmap>> deliver)
    {
        this.deliver = deliver;
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        try
        {
            if (Directory.Exists(folder))
            {
                watcher = new FileSystemWatcher(folder, "*.lnk");
                watcher.Created += PinChanged;
                watcher.Deleted += PinChanged;
                watcher.Renamed += PinChanged;
                watcher.Changed += PinChanged;
                watcher.EnableRaisingEvents = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { watcher?.Dispose(); watcher = null; }
        var thread = new Thread(Work) { IsBackground = true, Name = "Cove.Apps", Priority = ThreadPriority.BelowNormal };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Request(true);
    }
    private void PinChanged(object? sender, FileSystemEventArgs e) => Request(true);
    internal void Request(bool includePins = false, bool refreshIcons = false)
    {
        lock (gate)
        {
            if (stop) return;
            reread |= includePins || refreshIcons;
            reloadIcons |= refreshIcons;
            wake.Set();
        }
    }

    internal void RequestRecent(DockApp app, Action<IReadOnlyList<string>> done)
    {
        lock (gate)
        {
            if (stop) return;
            readRecent = () => done(DockRecent.Read(app));
            wake.Set();
        }
    }

    // A failed Shell extraction produces no bitmap. An explicit refresh
    // should retry it even if the application list has not changed.
    internal static bool NeedsIcon(DockApp app, DockApp[] previous, bool refreshIcons) =>
        refreshIcons || !previous.Any(p => p.Key == app.Key && p.Pin == app.Pin);

    private void Work()
    {
        using (wake)
            while (true)
            {
                wake.WaitOne();
                bool load, refreshIcons;
                Action? recent;
                lock (gate)
                {
                    if (stop) return;
                    recent = readRecent;
                    readRecent = null;
                    load = reread;
                    reread = false;
                    refreshIcons = reloadIcons;
                    reloadIcons = false;
                }
                var images = new Dictionary<string, Bitmap>();
                try
                {
                    try { recent?.Invoke(); }
                    catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.GetType().Name); }
                    if (load)
                    {
                        try { pins = DockPins.Read(TaskbarPins.Read()); }
                        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.GetType().Name); }
                    }
                    var next = DockModel.Group(pins, RunningApps.Read(), previous);
                    if (previous.Length == next.Length && previous.Zip(next).All(pair =>
                        pair.First.Key == pair.Second.Key && pair.First.Name == pair.Second.Name &&
                        pair.First.Pin == pair.Second.Pin && pair.First.Windows.SequenceEqual(pair.Second.Windows)) && !load) continue;
                    foreach (var app in next)
                    {
                        if (!NeedsIcon(app, previous, refreshIcons)) continue;
                        try
                        {
                            var icon = AppArtwork.Load(app.Pin, app.Windows.FirstOrDefault(), 96);
                            if (icon != null) images[app.Key] = icon;
                        }
                        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.GetType().Name); }
                    }
                    deliver(next, images);
                    previous = next;
                }
                catch (Exception ex)
                {
                    foreach (var image in images.Values) image.Dispose();
                    System.Diagnostics.Trace.WriteLine(ex.GetType().Name);
                }
            }
    }

    public void Dispose()
    {
        watcher?.Dispose();
        lock (gate)
        {
            if (stop) return;
            stop = true;
            wake.Set();
        }
    }
}
