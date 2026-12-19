//! Shell signals coalesce before any enumeration. Window names and icons stay
//! in memory. An unresponsive application cannot block the compositor thread.
use super::*;
use crate::apps::{self, App};
use std::{
    cell::Cell,
    collections::{HashMap, HashSet},
    sync::mpsc::{self, Sender},
    time::Duration,
};
use windows_sys::Win32::UI::Accessibility::*;
pub const WAKE: u32 = WM_APP + 40;
pub const GEOMETRY: u8 = 1;
pub const PROGRAMS: u8 = 2;
thread_local! {
    static TARGET:Cell<HWND>=const{Cell::new(null_mut())};
    static PENDING:Cell<u8>=const{Cell::new(0)};
}
unsafe extern "system" fn changed(
    _: HWINEVENTHOOK,
    event: u32,
    hwnd: HWND,
    obj: i32,
    child: i32,
    _: u32,
    _: u32,
) {
    if hwnd.is_null() || obj != OBJID_WINDOW || child != 0 {
        return;
    }
    let movement = event == EVENT_OBJECT_LOCATIONCHANGE;
    if (movement || event == EVENT_OBJECT_NAMECHANGE)
        && unsafe { GetAncestor(hwnd, GA_ROOT) } != hwnd
    {
        return;
    }
    let flags = if movement {
        GEOMETRY
    } else if event == EVENT_OBJECT_NAMECHANGE {
        PROGRAMS
    } else {
        GEOMETRY | PROGRAMS
    };
    PENDING.with(|q| {
        if q.replace(q.get() | flags) == 0 {
            TARGET.with(|target| unsafe {
                if !target.get().is_null() {
                    PostMessageW(target.get(), WAKE, 0, 0);
                }
            });
        }
    })
}
pub struct Hooks {
    owner: HWND,
    hooks: Vec<HWINEVENTHOOK>,
    pub shell: u32,
}
impl Hooks {
    pub fn new(owner: HWND) -> Self {
        TARGET.with(|c| c.set(owner));
        let mut hooks = Vec::new();
        unsafe {
            for (first, last) in [
                (EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND),
                (EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND),
                (EVENT_OBJECT_CREATE, EVENT_OBJECT_HIDE),
                (EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED),
                (EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE),
                (EVENT_OBJECT_NAMECHANGE, EVENT_OBJECT_NAMECHANGE),
            ] {
                let hook = SetWinEventHook(
                    first,
                    last,
                    null_mut(),
                    Some(changed),
                    0,
                    0,
                    WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS,
                );
                if !hook.is_null() {
                    hooks.push(hook)
                }
            }
            RegisterShellHookWindow(owner);
            Self {
                owner,
                hooks,
                shell: RegisterWindowMessageW(wide("SHELLHOOK").as_ptr()),
            }
        }
    }
    pub fn take() -> u8 {
        PENDING.with(|q| q.replace(0))
    }
}
impl Drop for Hooks {
    fn drop(&mut self) {
        unsafe {
            DeregisterShellHookWindow(self.owner);
            for h in self.hooks.drain(..) {
                UnhookWinEvent(h);
            }
        }
        TARGET.with(|c| c.set(null_mut()));
        Self::take();
    }
}

pub enum Update {
    Apps(Vec<App>),
    Icons(HashMap<String, image::Image>),
    Bin(bool),
    Games(HashSet<String>),
}
pub const WINDOWS: u8 = 1;
pub const PINS: u8 = 2;
pub const RECYCLE: u8 = 4;
pub const GAMES: u8 = 8;
pub const ALL: u8 = 15;
pub struct Feed {
    tx: Sender<u8>,
    _pins: Option<PinWatch>,
}
impl Feed {
    pub fn start(dir: PathBuf, publish: impl Fn(Update) + Send + 'static) -> Self {
        let (tx, rx) = mpsc::channel::<u8>();
        let pins = PinWatch::start(dir.join("DockPins"), tx.clone());
        std::thread::spawn(move || {
            let _com = Apartment::init(true);
            let mut links = Vec::new();
            let mut apps = Vec::new();
            let mut icons = HashMap::new();
            let mut missing = HashSet::new();
            let mut bin = None;
            let mut next_pins = 0;
            let mut next_bin = 0;
            let mut next_games = 0;
            let mut requests = ALL;
            loop {
                for r in rx.try_iter() {
                    requests |= r
                }
                if requests & PINS != 0 || now() >= next_pins {
                    let discovered = shell::pins(&dir);
                    if requests == ALL || discovered != links {
                        icons.clear();
                    }
                    links = discovered;
                    next_pins = now() + 30000;
                    missing.clear();
                    requests |= WINDOWS;
                }
                if requests & WINDOWS != 0 {
                    let updated = apps::group(links.clone(), shell::windows(), &apps);
                    if apps != updated {
                        publish(Update::Apps(updated.clone()));
                        apps = updated;
                    }
                }
                if requests & RECYCLE != 0 || now() >= next_bin {
                    if let Some(full) = image::recycle_full()
                        && bin != Some(full)
                    {
                        bin = Some(full);
                        publish(Update::Bin(full))
                    }
                    next_bin = now() + 30000;
                }
                if requests & GAMES != 0 || now() >= next_games {
                    publish(Update::Games(visibility::games()));
                    next_games = now() + 300000;
                }
                let old = icons.len();
                icons.retain(|key, _| apps.iter().any(|a| &a.key == key));
                let mut changed = icons.len() != old;
                for a in &apps {
                    if !icons.contains_key(&a.key) && !missing.contains(&a.key) {
                        if let Some(icon) = image::app_icon(a) {
                            icons.insert(a.key.clone(), icon);
                            changed = true;
                        } else {
                            missing.insert(a.key.clone());
                        }
                    }
                }
                if changed {
                    publish(Update::Icons(icons.clone()))
                }
                requests = match rx.recv_timeout(Duration::from_secs(8)) {
                    Ok(r) => r,
                    Err(mpsc::RecvTimeoutError::Timeout) => WINDOWS,
                    Err(_) => break,
                };
            }
        });
        Self { tx, _pins: pins }
    }
    pub fn refresh(&self, flags: u8) {
        let _ = self.tx.send(flags);
    }
}

use std::{
    os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle},
    sync::Arc,
};
use windows_sys::Win32::Storage::FileSystem::{
    FILE_NOTIFY_CHANGE_FILE_NAME, FILE_NOTIFY_CHANGE_LAST_WRITE, FindCloseChangeNotification,
    FindFirstChangeNotificationW, FindNextChangeNotification,
};

struct RegistryWatch {
    key: HKEY,
    event: Handle,
}
impl RegistryWatch {
    fn new() -> Option<Self> {
        unsafe {
            let event = Handle::new(CreateEventW(null(), 0, 0, null()))?;
            let mut key = null_mut();
            if RegOpenKeyExW(
                HKEY_CURRENT_USER,
                wide(shell::TASKBAND).as_ptr(),
                0,
                KEY_NOTIFY,
                &mut key,
            ) != 0
            {
                return None;
            }
            let watch = Self { key, event };
            watch.arm().then_some(watch)
        }
    }
    fn arm(&self) -> bool {
        unsafe {
            RegNotifyChangeKeyValue(
                self.key,
                0,
                REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC,
                self.event.0,
                1,
            ) == 0
        }
    }
}
impl Drop for RegistryWatch {
    fn drop(&mut self) {
        unsafe {
            RegCloseKey(self.key);
        }
    }
}
struct Directory(HANDLE);
impl Drop for Directory {
    fn drop(&mut self) {
        unsafe {
            FindCloseChangeNotification(self.0);
        }
    }
}
// Local and packaged pins may change independently. Debounce shell writes as
// a group, and keep a timer fallback for unavailable folders or notification APIs.
struct PinWatch(Arc<OwnedHandle>);
impl PinWatch {
    fn start(local: PathBuf, tx: Sender<u8>) -> Option<Self> {
        unsafe {
            let stop = CreateEventW(null(), 1, 0, null());
            if stop.is_null() {
                return None;
            }
            let stop = Arc::new(OwnedHandle::from_raw_handle(stop));
            let watch = Self(stop.clone());
            std::thread::spawn(move || {
                let mut key = RegistryWatch::new();
                let mut dirs = [local, shell::taskbar_dir()]
                    .into_iter()
                    .filter_map(|dir| {
                        if !dir.is_absolute() || dir.to_string_lossy().starts_with('\\') {
                            return None;
                        }
                        let h = FindFirstChangeNotificationW(
                            wide(&dir).as_ptr(),
                            0,
                            FILE_NOTIFY_CHANGE_LAST_WRITE | FILE_NOTIFY_CHANGE_FILE_NAME,
                        );
                        if h == INVALID_HANDLE_VALUE || h.is_null() {
                            None
                        } else {
                            Some(Directory(h))
                        }
                    })
                    .collect::<Vec<_>>();
                let mut pending = false;
                loop {
                    let mut handles = vec![stop.as_raw_handle()];
                    if let Some(reg) = &key {
                        handles.push(reg.event.0)
                    }
                    handles.extend(dirs.iter().map(|d| d.0));
                    if handles.len() == 1 && !pending {
                        break;
                    }
                    let n = WaitForMultipleObjects(
                        handles.len() as u32,
                        handles.as_ptr(),
                        0,
                        if pending { 230 } else { INFINITE },
                    );
                    if n == WAIT_OBJECT_0 || n == WAIT_FAILED {
                        break;
                    }
                    if n == WAIT_TIMEOUT {
                        if tx.send(PINS).is_err() {
                            break;
                        }
                        pending = false;
                        continue;
                    }
                    pending = true;
                    if n == 1
                        && let Some(reg) = &key
                    {
                        if !reg.arm() {
                            key = None
                        }
                    } else {
                        let index = n as usize - 1 - usize::from(key.is_some());
                        if dirs
                            .get(index)
                            .is_some_and(|d| FindNextChangeNotification(d.0) == 0)
                        {
                            dirs.remove(index);
                        }
                    }
                }
            });
            Some(watch)
        }
    }
}
impl Drop for PinWatch {
    fn drop(&mut self) {
        unsafe {
            SetEvent(self.0.as_raw_handle());
        }
    }
}
