using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Playback = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Cove;

// The host serializes reads and commands. WinRT callbacks can arrive on any
// thread, including while metadata is in flight. They only invalidate and signal.
internal sealed class LocalMedia(Action changed) : IDisposable
{
    private Action? notify = changed;
    private Manager? manager;
    private Session? watched;
    private long route, metadata;
    private long watchedRoute, displayedRoute, displayedMetadata;
    private Playback displayedState;
    private TrackInfo? displayed;

    private void RouteChanged(Manager sender, object args)
    {
        Interlocked.Increment(ref route);
        Volatile.Read(ref notify)?.Invoke();
    }

    private void MetadataChanged(Session sender, object args)
    {
        Interlocked.Increment(ref metadata);
        Volatile.Read(ref notify)?.Invoke();
    }

    private void PlaybackChanged(Session sender, object args) => Volatile.Read(ref notify)?.Invoke();

    // A projection may return a different managed wrapper for the same object.
    // Compare the underlying COM identities, not titles or managed references.
    private static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046");
    private static bool Same(Manager owner, Session a, Session? b, bool unchangedRoute)
    {
        if (b is null) return false;
        if (a == b) return true;
        using var left = ((WinRT.IWinRTObject)a).NativeObject.As(IUnknown);
        using var right = ((WinRT.IWinRTObject)b).NativeObject.As(IUnknown);
        if (left.ThisPtr == right.ThisPtr) return true;
        // Some brokers return fresh proxies. Never match by app id across
        // session changes, or when two tabs from the same app could match.
        if (!unchangedRoute) return false;
        string id = a.SourceAppUserModelId;
        return !string.IsNullOrWhiteSpace(id) && b.SourceAppUserModelId == id &&
            owner.GetSessions().Count(s => s.SourceAppUserModelId == id) == 1;
    }

    private Session? Watch(Manager owner, long version)
    {
        var current = owner.GetCurrentSession();
        if (watched is not null && Same(owner, watched, current, watchedRoute == version))
        {
            watchedRoute = version;
            return watched;
        }
        Unwatch();
        if (current is null) return null;
        watched = current;
        watchedRoute = version;
        current.MediaPropertiesChanged += MetadataChanged;
        current.PlaybackInfoChanged += PlaybackChanged;
        return current;
    }

    internal async Task<TrackInfo?> Read()
    {
        var previous = displayed;
        var previousSession = watched;
        displayed = null;
        if (Volatile.Read(ref notify) == null) return null;
        try
        {
            if (manager is null)
            {
                var requested = await Manager.RequestAsync();
                if (Volatile.Read(ref notify) == null || requested is null) return null;
                manager = requested;
                requested.CurrentSessionChanged += RouteChanged;
                requested.SessionsChanged += RouteChanged;
            }
            var owner = manager;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                long version = Volatile.Read(ref route);
                var current = Watch(owner, version);
                if (current is null) return null;
                long track = Volatile.Read(ref metadata);
                string title = "", artist = "";
                try
                {
                    var properties = await current.TryGetMediaPropertiesAsync();
                    title = Clean(properties?.Title);
                    artist = Clean(properties?.Artist);
                }
                catch (Exception) { } // Some players expose controls without metadata.
                if (Volatile.Read(ref notify) == null) return null;
                if (version != Volatile.Read(ref route) || track != Volatile.Read(ref metadata) ||
                    !Same(owner, current, owner.GetCurrentSession(), true)) continue;
                var info = current.GetPlaybackInfo();
                var buttons = info.Controls;
                var state = info.PlaybackStatus;
                if (state == Playback.Closed) return null;
                bool playing = state == Playback.Playing;
                bool play = state != Playback.Changing && (buttons.IsPlayPauseToggleEnabled ||
                    (playing ? buttons.IsPauseEnabled : buttons.IsPlayEnabled));
                var result = new TrackInfo(title.Length > 0 ? title : "媒体播放", artist, playing,
                    buttons.IsPreviousEnabled, play, buttons.IsNextEnabled);
                if (version != Volatile.Read(ref route) || track != Volatile.Read(ref metadata)) continue;
                // A routine refresh during a mouse click must preserve the press
                // identity, but a new session with the same title must not.
                if (previous == result && ReferenceEquals(previousSession, current) &&
                    displayedRoute == version && displayedMetadata == track && displayedState == state)
                    return displayed = previous;
                displayedRoute = version;
                displayedMetadata = track;
                displayedState = state;
                return displayed = result;
            }
        }
        catch (Exception) { Disconnect(); } // Reacquire a failed broker on the next read.
        return null;
    }

    private static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return text[..Math.Min(180, text.Length)].Replace('\n', ' ').Replace('\r', ' ').Trim();
    }

    private bool Valid => Volatile.Read(ref notify) != null && displayedRoute == Volatile.Read(ref route) &&
        displayedMetadata == Volatile.Read(ref metadata);

    internal async Task<bool> Send(Command action)
    {
        if (displayed is not { } snapshot || manager is not { } owner || watched is not { } current || !Valid)
            return false;
        try
        {
            // Never redirect a click to a player that became current after rendering.
            if (!Same(owner, current, owner.GetCurrentSession(), true)) return false;
            var info = current.GetPlaybackInfo();
            var buttons = info.Controls;
            var state = info.PlaybackStatus;
            if (!Valid || state == Playback.Closed) return false;
            if (action == Quick.Previous) return snapshot.Previous && buttons.IsPreviousEnabled && await current.TrySkipPreviousAsync();
            if (action == Quick.Next) return snapshot.Next && buttons.IsNextEnabled && await current.TrySkipNextAsync();
            if (action != Quick.Play || !snapshot.Play || state != displayedState) return false;
            if (snapshot.Playing && buttons.IsPauseEnabled) return await current.TryPauseAsync();
            if (!snapshot.Playing && buttons.IsPlayEnabled) return await current.TryPlayAsync();
            return buttons.IsPlayPauseToggleEnabled && await current.TryTogglePlayPauseAsync();
        }
        catch (Exception) { displayed = null; return false; }
    }

    private void Unwatch()
    {
        displayed = null;
        if (watched is not { } old) return;
        watched = null;
        // A player may already have exited. Attempt each revocation independently.
        try { old.MediaPropertiesChanged -= MetadataChanged; } catch (Exception) { }
        try { old.PlaybackInfoChanged -= PlaybackChanged; } catch (Exception) { }
    }

    private void Disconnect()
    {
        Unwatch();
        if (manager is not { } old) return;
        manager = null;
        try { old.CurrentSessionChanged -= RouteChanged; } catch (Exception) { }
        try { old.SessionsChanged -= RouteChanged; } catch (Exception) { }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref notify, null);
        Disconnect();
    }
}
