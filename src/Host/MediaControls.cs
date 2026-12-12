using Timer = System.Windows.Forms.Timer;

namespace Cove;

// One system media session for every display and the control centre. The
// manager may notify on a worker thread; only the UI thread publishes tracks.
internal sealed partial class DesktopSession
{
    private readonly Timer mediaTimer = new();
    private readonly SemaphoreSlim mediaGate = new(1, 1);
    private LocalMedia? media;
    private int mediaPosted;
    private bool sendingMedia;
    internal TrackInfo? CurrentTrack { get; private set; }

    internal void SyncMedia()
    {
        if (exiting) return;
        if (options.MenuBar || windows.Any(w => w.WantsMedia))
        {
            media ??= new LocalMedia(QueueMedia);
            ScheduleMedia(50);
        }
        else if (media != null)
        {
            mediaTimer.Stop();
            media.Dispose();
            media = null;
            PublishTrack(null);
        }
    }

    private void QueueMedia()
    {
        if (Interlocked.Exchange(ref mediaPosted, 1) != 0) return;
        Post(() =>
        {
            Interlocked.Exchange(ref mediaPosted, 0);
            ScheduleMedia(65);
        });
    }

    private void ScheduleMedia(int interval)
    {
        if (exiting || media == null || (mediaTimer.Enabled && mediaTimer.Interval <= interval)) return;
        mediaTimer.Interval = interval;
        mediaTimer.Start();
    }

    private void PublishTrack(TrackInfo? next)
    {
        var previous = CurrentTrack;
        CurrentTrack = next;
        if (previous == next) return;
        foreach (var window in windows) window.ReceiveMedia(next);
    }

    private async void ReadMedia()
    {
        mediaTimer.Stop();
        if (exiting || media is not { } source) return;
        if (!mediaGate.Wait(0)) { ScheduleMedia(250); return; }
        try
        {
            var track = await source.Read();
            if (exiting || media != source) return;
            PublishTrack(track);
            // Slow fallback for providers which omit a session notification.
            ScheduleMedia(track == null ? 30000 : 12000);
        }
        finally { mediaGate.Release(); }
    }

    internal async void SendMedia(PreviewWindow owner, Command command)
    {
        if (exiting || sendingMedia || media is not { } source || CurrentTrack is not { } expected) return;
        sendingMedia = true;
        await mediaGate.WaitAsync();
        try
        {
            if (exiting || media != source || !ReferenceEquals(expected, CurrentTrack) || owner.IsDisposed) return;
            bool handled = await source.Send(command);
            if (exiting || media != source) return;
            if (!handled && !owner.IsDisposed) owner.MediaUnavailable();
            ScheduleMedia(110);
        }
        finally
        {
            sendingMedia = false;
            mediaGate.Release();
        }
    }
}

internal sealed partial class PreviewWindow
{
    internal bool WantsMedia => ControlsOpen;
    internal void MediaUnavailable() => Notice("播放器状态已改变或暂时无法控制。");

    internal void ReceiveMedia(TrackInfo? track)
    {
        if (stopping || IsDisposed) return;
        if (!ReferenceEquals(track, pressedTrack)) pressedTrack = null;
        var old = scene.MediaDamage;
        scene.SetHeaderTrack(track);
        if (ControlsOpen) UpdateQuick(scene.Details with { Track = track });
        if (!Ready || Suspended || !scene.State.MenuBar) return;
        var changed = Rectangle.Union(old, scene.MediaDamage);
        var pointer = PointToClient(Cursor.Position);
        if (changed.Contains(pointer)) HighlightHeader(scene.Hit(pointer), refresh: true);
        Redraw(changed);
    }
}
