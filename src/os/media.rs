//! The UI gets value snapshots. Broker callbacks just invalidate the snapshot and
//! wake a single MTA worker. Commands are bound to the track seen on mouse-down.
use super::Apartment;
use std::{
    sync::{
        Arc,
        atomic::{AtomicU64, Ordering},
        mpsc::{self, RecvTimeoutError, Sender},
    },
    time::Duration,
};
use windows::{
    Foundation::TypedEventHandler,
    Media::{
        Control::{
            GlobalSystemMediaTransportControlsSession as Session,
            GlobalSystemMediaTransportControlsSessionManager as Manager,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus as Playback,
        },
        MediaPlaybackType,
    },
    core::{IUnknown, Interface, Result},
};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Transport {
    Previous,
    Toggle,
    Next,
}
#[derive(Clone, Debug, PartialEq, Eq, Default)]
pub struct Track {
    pub title: String,
    pub artist: String,
    pub playing: bool,
    pub previous: bool,
    pub toggle: bool,
    pub next: bool,
    pub in_header: bool,
    pub revision: u64,
}
impl Track {
    pub fn enabled(&self, key: Transport) -> bool {
        match key {
            Transport::Previous => self.previous,
            Transport::Toggle => self.toggle,
            Transport::Next => self.next,
        }
    }
    pub fn label(&self) -> String {
        if self.artist.is_empty() {
            self.title.clone()
        } else {
            format!("{} · {}", self.title, self.artist)
        }
    }
}
fn media_type(
    info: Option<MediaPlaybackType>,
    properties: Option<MediaPlaybackType>,
) -> Option<MediaPlaybackType> {
    [info, properties]
        .into_iter()
        .flatten()
        .find(|kind| matches!(*kind, MediaPlaybackType::Video | MediaPlaybackType::Image))
        .or(info)
        .or(properties)
}
fn show_capsule(state: Playback, kind: Option<MediaPlaybackType>, title: &str) -> bool {
    matches!(state, Playback::Playing | Playback::Paused)
        && !title.trim().is_empty()
        && !matches!(
            kind,
            Some(MediaPlaybackType::Video | MediaPlaybackType::Image)
        )
}
fn clean(s: &str) -> String {
    s.split_whitespace()
        .collect::<Vec<_>>()
        .join(" ")
        .chars()
        .take(180)
        .collect()
}

enum Request {
    Refresh,
    Send(Transport, u64),
    Stop,
}
#[derive(Clone)]
struct Signal {
    tx: Sender<Request>,
    generation: Arc<AtomicU64>,
}
impl Signal {
    fn invalidate(&self) -> Result<()> {
        self.generation.fetch_add(1, Ordering::SeqCst);
        let _ = self.tx.send(Request::Refresh);
        Ok(())
    }
    fn version(&self) -> u64 {
        self.generation.load(Ordering::SeqCst)
    }
}
struct Watched {
    session: Session,
    info: Option<i64>,
    meta: Option<i64>,
}
impl Watched {
    fn new(session: Session, signal: &Signal) -> Self {
        let a = signal.clone();
        let b = signal.clone();
        let info = session
            .PlaybackInfoChanged(&TypedEventHandler::new(move |_, _| a.invalidate()))
            .ok();
        let meta = session
            .MediaPropertiesChanged(&TypedEventHandler::new(move |_, _| b.invalidate()))
            .ok();
        Self {
            session,
            info,
            meta,
        }
    }
}
impl Drop for Watched {
    fn drop(&mut self) {
        if let Some(id) = self.info {
            let _ = self.session.RemovePlaybackInfoChanged(id);
        }
        if let Some(id) = self.meta {
            let _ = self.session.RemoveMediaPropertiesChanged(id);
        }
    }
}
struct Broker {
    manager: Manager,
    watch: Option<Watched>,
    route: Option<i64>,
    sessions: Option<i64>,
    signal: Signal,
}
impl Drop for Broker {
    fn drop(&mut self) {
        if let Some(id) = self.route {
            let _ = self.manager.RemoveCurrentSessionChanged(id);
        }
        if let Some(id) = self.sessions {
            let _ = self.manager.RemoveSessionsChanged(id);
        }
    }
}
impl Broker {
    fn new(signal: &Signal) -> Result<Self> {
        let manager = Manager::RequestAsync()?.join()?;
        let a = signal.clone();
        let b = signal.clone();
        let route = manager
            .CurrentSessionChanged(&TypedEventHandler::new(move |_, _| a.invalidate()))
            .ok();
        let sessions = manager
            .SessionsChanged(&TypedEventHandler::new(move |_, _| b.invalidate()))
            .ok();
        Ok(Self {
            manager,
            watch: None,
            route,
            sessions,
            signal: signal.clone(),
        })
    }
    fn same(&self, a: &Session, b: &Session) -> bool {
        if a == b
            || matches!((a.cast::<IUnknown>(),b.cast::<IUnknown>()),(Ok(left),Ok(right)) if left==right)
        {
            return true;
        }
        let Ok(id) = a.SourceAppUserModelId() else {
            return false;
        };
        if id.is_empty() || b.SourceAppUserModelId().ok().as_ref() != Some(&id) {
            return false;
        }
        self.manager.GetSessions().is_ok_and(|v| {
            v.into_iter()
                .filter(|s| s.SourceAppUserModelId().ok().as_ref() == Some(&id))
                .count()
                == 1
        })
    }
    fn read(&mut self, old: Option<&Track>) -> Result<Option<Track>> {
        let Ok(s) = self.manager.GetCurrentSession() else {
            self.watch = None;
            return Ok(None);
        };
        let same = self
            .watch
            .as_ref()
            .is_some_and(|w| self.same(&w.session, &s));
        if !same || old.is_none_or(|track| track.revision != self.signal.version()) {
            self.watch = Some(Watched::new(s.clone(), &self.signal));
            if !same {
                self.signal.generation.fetch_add(1, Ordering::SeqCst);
            }
        }
        let revision = self.signal.version();
        let info = s.GetPlaybackInfo()?;
        let state = info.PlaybackStatus()?;
        if state == Playback::Closed {
            return Ok(None);
        }
        let props = s.TryGetMediaPropertiesAsync().and_then(|op| op.join()).ok();
        let title = props
            .as_ref()
            .and_then(|p| p.Title().ok())
            .map(|t| clean(&t.to_string_lossy()))
            .unwrap_or_default();
        let artist = props
            .as_ref()
            .and_then(|p| p.Artist().ok())
            .map(|t| clean(&t.to_string_lossy()))
            .unwrap_or_default();
        // Some players only set the media type on the metadata, others only
        // on the playback information. An explicit video or image wins.
        let kind = media_type(
            info.PlaybackType().and_then(|r| r.Value()).ok(),
            props
                .as_ref()
                .and_then(|p| p.PlaybackType().and_then(|r| r.Value()).ok()),
        );
        let buttons = info.Controls()?;
        let playing = state == Playback::Playing;
        let toggle = state != Playback::Changing
            && (buttons.IsPlayPauseToggleEnabled()?
                || if playing {
                    buttons.IsPauseEnabled()?
                } else {
                    buttons.IsPlayEnabled()?
                });
        if revision != self.signal.version() || !self.same(&s, &self.manager.GetCurrentSession()?) {
            return Ok(None);
        }
        Ok(Some(Track {
            in_header: show_capsule(state, kind, &title),
            title: if title.is_empty() {
                "媒体播放".into()
            } else {
                title
            },
            artist,
            playing,
            previous: buttons.IsPreviousEnabled()?,
            next: buttons.IsNextEnabled()?,
            toggle,
            revision,
        }))
    }
    fn send(&self, action: Transport, track: &Track) -> Result<bool> {
        let Some(w) = &self.watch else {
            return Ok(false);
        };
        let s = &w.session;
        if track.revision != self.signal.version()
            || !track.enabled(action)
            || !self.same(s, &self.manager.GetCurrentSession()?)
        {
            return Ok(false);
        }
        let info = s.GetPlaybackInfo()?;
        let buttons = info.Controls()?;
        let state = info.PlaybackStatus()?;
        if track.revision != self.signal.version()
            || state == Playback::Closed
            || track.playing != (state == Playback::Playing)
        {
            return Ok(false);
        }
        match action {
            Transport::Previous if buttons.IsPreviousEnabled()? => s.TrySkipPreviousAsync()?.join(),
            Transport::Next if buttons.IsNextEnabled()? => s.TrySkipNextAsync()?.join(),
            Transport::Toggle if track.playing && buttons.IsPauseEnabled()? => {
                s.TryPauseAsync()?.join()
            }
            Transport::Toggle if !track.playing && buttons.IsPlayEnabled()? => {
                s.TryPlayAsync()?.join()
            }
            Transport::Toggle if buttons.IsPlayPauseToggleEnabled()? => {
                s.TryTogglePlayPauseAsync()?.join()
            }
            _ => Ok(false),
        }
    }
}

pub struct Media(Sender<Request>);
impl Drop for Media {
    fn drop(&mut self) {
        let _ = self.0.send(Request::Stop);
    }
}
impl Media {
    pub fn start(publish: impl Fn(Option<Track>) + Send + 'static) -> Self {
        let (tx, rx) = mpsc::channel();
        let signal = Signal {
            tx: tx.clone(),
            generation: Arc::default(),
        };
        std::thread::spawn(move || {
            let Ok(_com) = Apartment::init(false) else {
                return;
            };
            let mut broker = None;
            let mut last = None;
            loop {
                if broker.is_none() {
                    broker = Broker::new(&signal).ok()
                }
                let next = match broker.as_mut().map(|b| b.read(last.as_ref())) {
                    Some(Ok(value)) => value,
                    _ => {
                        broker = None;
                        None
                    }
                };
                if next != last {
                    last = next;
                    publish(last.clone());
                }
                match rx.recv_timeout(Duration::from_secs(if broker.is_some() { 15 } else { 5 })) {
                    Ok(Request::Send(key, id)) => {
                        if let (Some(b), Some(track)) = (&broker, &last)
                            && track.revision == id
                        {
                            let _ = b.send(key, track);
                        }
                    }
                    Ok(Request::Stop) | Err(RecvTimeoutError::Disconnected) => break,
                    _ => (),
                }
            }
        });
        Self(tx)
    }
    pub fn send(&self, action: Transport, id: u64) {
        let _ = self.0.send(Request::Send(action, id));
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn no_empty_slot() {
        for kind in [MediaPlaybackType::Video, MediaPlaybackType::Image] {
            for pair in [
                (Some(kind), None),
                (None, Some(kind)),
                (Some(MediaPlaybackType::Music), Some(kind)),
            ] {
                assert!(!show_capsule(
                    Playback::Playing,
                    media_type(pair.0, pair.1),
                    "title"
                ))
            }
        }
        for state in [
            Playback::Opened,
            Playback::Closed,
            Playback::Stopped,
            Playback::Changing,
        ] {
            assert!(!show_capsule(state, None, "old track"));
        }
        assert!(!show_capsule(Playback::Playing, None, "   "));
        assert!(!show_capsule(
            Playback::Playing,
            Some(MediaPlaybackType::Video),
            "movie"
        ));
        assert!(show_capsule(
            Playback::Paused,
            Some(MediaPlaybackType::Music),
            "track"
        ));
        assert!(show_capsule(Playback::Playing, None, "track"));
    }
}
