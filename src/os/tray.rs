//! Notification-area adapter. Only active during a taskbar lease. Explorer
//! receives the original messages and remains the authority for registration.
use super::*;
use crate::{config::TrayLayout, ui::TrayItem};
use image::Image;
use sha2::{Digest, Sha256};
use std::{
    cell::{Cell, RefCell},
    path::Path,
    sync::{atomic::Ordering, mpsc},
    thread,
    time::Duration,
};
use windows_sys::Win32::{
    System::{DataExchange::COPYDATASTRUCT, LibraryLoader::GetModuleHandleW},
    UI::Shell::*,
};

pub const CALLBACK: u32 = WM_APP + 15;
const STOP: u32 = WM_APP + 116;
const RELOAD: u32 = WM_APP + 117;
const CLASS: &str = "Shell_TrayWnd";
pub fn created() -> u32 {
    unsafe { RegisterWindowMessageW(wide("TaskbarCreated").as_ptr()) }
}
pub struct Indicator(NOTIFYICONDATAW);
impl Indicator {
    pub fn add(owner: HWND, icon: HICON) -> Self {
        let mut info = NOTIFYICONDATAW {
            cbSize: size_of::<NOTIFYICONDATAW>() as u32,
            hWnd: owner,
            hIcon: icon,
            uID: 1,
            uFlags: NIF_ICON | NIF_MESSAGE | NIF_TIP,
            uCallbackMessage: CALLBACK,
            ..Default::default()
        };
        copy_str(&mut info.szTip, "Cove · 桌面设置");
        let i = Self(info);
        i.refresh();
        i
    }
    pub fn refresh(&self) {
        unsafe {
            if Shell_NotifyIconW(NIM_ADD, &self.0) == 0 {
                Shell_NotifyIconW(NIM_MODIFY, &self.0);
            }
        }
    }
}
impl Drop for Indicator {
    fn drop(&mut self) {
        unsafe {
            Shell_NotifyIconW(NIM_DELETE, &self.0);
        }
    }
}

#[derive(Default)]
struct Update {
    op: u32,
    hwnd: isize,
    pid: u32,
    uid: u32,
    guid: String,
    msg: u32,
    tip: Option<String>,
    hidden: Option<bool>,
    version: u32,
    image: Option<Image>,
}
fn decode(buf: &[u8]) -> Option<Update> {
    if !(32..=4096).contains(&buf.len()) {
        return None;
    }
    let word = |offset: usize| u32::from_le_bytes(buf[offset..offset + 4].try_into().unwrap());
    let op = word(4);
    let flags = word(20);
    if !matches!(op, NIM_ADD | NIM_MODIFY | NIM_DELETE | NIM_SETVERSION) {
        return None;
    }
    let mut event = Update {
        op,
        hwnd: word(12) as isize,
        uid: word(16),
        ..Default::default()
    };
    if flags & NIF_GUID != 0 && buf.len() >= 960 {
        let bytes = &buf[944..960];
        if bytes.iter().any(|&x| x != 0) {
            let order = [3usize, 2, 1, 0, 5, 4, 7, 6, 8, 9, 10, 11, 12, 13, 14, 15];
            event.guid = order.map(|i| format!("{:02x}", bytes[i])).concat();
            if matches!(
                event.guid.as_str(),
                "7820ae7323e3422982c1e41cb67d5b9c"
                    | "7820ae7423e3422982c1e41cb67d5b9c"
                    | "7820ae7523e3422982c1e41cb67d5b9c"
            ) {
                return None;
            }
        }
    }
    if op == NIM_SETVERSION && buf.len() >= 812 {
        event.version = word(808)
    }
    if op == NIM_ADD || op == NIM_MODIFY {
        if flags & NIF_MESSAGE != 0 {
            event.msg = word(24)
        }
        if flags & NIF_TIP != 0 {
            let text = buf[32..]
                .as_chunks::<2>()
                .0
                .iter()
                .take(128)
                .map(|b| u16::from_le_bytes([b[0], b[1]]))
                .collect::<Vec<_>>();
            event.tip = Some(string(&text).trim().to_string());
        }
        if flags & NIF_STATE != 0 && buf.len() >= 296 && word(292) & 1 != 0 {
            event.hidden = Some(word(288) & 1 != 0);
        }
    }
    Some(event)
}
fn receive(buf: &[u8]) -> Option<Update> {
    let mut v = decode(buf)?;
    v.pid = pid(v.hwnd as HWND);
    if v.pid == 0 || v.pid == std::process::id() {
        return None;
    }
    if matches!(v.op, NIM_ADD | NIM_MODIFY) && buf[20] & NIF_ICON as u8 != 0 {
        let h = u32::from_le_bytes(buf[28..32].try_into().ok()?) as HICON;
        if !h.is_null() {
            unsafe {
                let copy = CopyIcon(h);
                if !copy.is_null() {
                    v.image = image::icon(copy);
                    DestroyIcon(copy);
                }
            }
        }
    }
    Some(v)
}

struct Sender {
    tx: mpsc::SyncSender<Update>,
    notify: isize,
    message: u32,
}
thread_local! {
    static SENDER:RefCell<Option<Sender>>=const{RefCell::new(None)};
    static TIMER:Cell<(u32,u32,u64)>=const{Cell::new((0,0,0))};
    static CREATED:Cell<u32>=const{Cell::new(0)};
}
fn settle(hwnd: HWND, forced: bool) {
    if edges::ROUTING.load(Ordering::Acquire) {
        return;
    }
    let (mut samples, mut stable, mut last) = TIMER.get();
    let shell = taskbar::explorer_tray();
    unsafe {
        let front = FindWindowExW(null_mut(), null_mut(), wide(CLASS).as_ptr(), null()) == hwnd;
        if !front {
            SetWindowPos(
                hwnd,
                HWND_TOPMOST,
                0,
                0,
                0,
                0,
                SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE,
            );
            stable = 0
        } else if !shell.is_null() && IsWindowVisible(shell) == 0 {
            stable += 1
        } else {
            stable = 0
        }
        samples += 1;
        if forced || stable >= 4 || samples >= 32 {
            if !forced {
                KillTimer(hwnd, 1);
            }
            if !shell.is_null() && (last == 0 || now() - last >= 4000) {
                last = now();
                SendNotifyMessageW(HWND_BROADCAST, CREATED.get(), 0, 0);
            }
        }
    }
    TIMER.set((samples, stable, last));
}
unsafe extern "system" fn bridge_proc(h: HWND, msg: u32, w: usize, l: isize) -> isize {
    unsafe {
        if msg == STOP {
            PostQuitMessage(0);
            return 0;
        }
        if msg == WM_CLOSE {
            return 0;
        }
        if msg == WM_TIMER || msg == RELOAD {
            settle(h, msg == RELOAD);
            return 0;
        }
        if msg != 0 && msg == CREATED.get() && !edges::ROUTING.load(Ordering::Acquire) {
            SetWindowPos(
                h,
                HWND_TOPMOST,
                0,
                0,
                0,
                0,
                SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE,
            );
        }
        if msg == WM_COPYDATA && l != 0 {
            // Windows has already marshalled WM_COPYDATA for this synchronous call.
            // No borrowed pointer or icon handle survives the return to the sender.
            let packet = &*(l as *const COPYDATASTRUCT);
            if !matches!(packet.dwData, 0 | 1 | 3)
                || packet.lpData.is_null()
                || !(1..=4096).contains(&packet.cbData)
            {
                return 0;
            }
            if packet.dwData == 1 {
                let data =
                    std::slice::from_raw_parts(packet.lpData.cast::<u8>(), packet.cbData as usize);
                if let Some(v) = receive(data) {
                    SENDER.with(|slot| {
                        if let Some(tx) = slot.borrow().as_ref()
                            && tx.tx.try_send(v).is_ok()
                        {
                            PostMessageW(tx.notify as HWND, tx.message, 0, 0);
                        }
                    });
                }
            }
            let shell = taskbar::explorer_tray();
            let mut result = 0;
            if !shell.is_null()
                && shell != h
                && SendMessageTimeoutW(
                    shell,
                    msg,
                    w,
                    l,
                    SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT,
                    600,
                    &mut result,
                ) != 0
            {
                return result as isize;
            }
            return 0;
        }
        DefWindowProcW(h, msg, w, l)
    }
}

struct Bridge {
    hwnd: isize,
    receiver: mpsc::Receiver<Update>,
    thread: Option<thread::JoinHandle<()>>,
}
impl Bridge {
    fn new(notify: HWND, message: u32) -> Option<Self> {
        let (tx, receiver) = mpsc::sync_channel(512);
        let (ready, rx) = mpsc::sync_channel(1);
        let notify = notify as isize;
        let thread = thread::spawn(move || {
            let Ok(_com) = Apartment::init(true) else {
                return;
            };
            let created = created();
            if created == 0 || taskbar::explorer_tray().is_null() {
                return;
            }
            if Native::register(CLASS, Some(bridge_proc), null_mut()).is_err() {
                return;
            }
            CREATED.set(created);
            SENDER.replace(Some(Sender {
                tx,
                notify,
                message,
            }));
            if let Ok(window) = Native::create(
                CLASS,
                "Cove · System tray",
                WS_POPUP,
                WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
                Bounds::default(),
                null_mut(),
            ) && ready.send(window.0 as isize).is_ok()
            {
                unsafe {
                    SetTimer(window.0, 1, 250, None);
                    let mut msg = MSG::default();
                    while GetMessageW(&mut msg, null_mut(), 0, 0) > 0 {
                        TranslateMessage(&msg);
                        DispatchMessageW(&msg);
                    }
                }
            }
            SENDER.take();
            unsafe {
                UnregisterClassW(wide(CLASS).as_ptr(), GetModuleHandleW(null()));
            }
        });
        let hwnd = rx.recv_timeout(Duration::from_secs(2)).ok()?;
        Some(Self {
            hwnd,
            receiver,
            thread: Some(thread),
        })
    }
}
impl Drop for Bridge {
    fn drop(&mut self) {
        if let Some(thread) = self.thread.take() {
            if pid(self.hwnd as HWND) == std::process::id() {
                unsafe {
                    PostMessageW(self.hwnd as HWND, STOP, 0, 0);
                }
            }
            for _ in 0..100 {
                if thread.is_finished() {
                    let _ = thread.join();
                    break;
                }
                thread::sleep(Duration::from_millis(10));
            }
        }
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Button {
    Left,
    Double,
    Middle,
    Right,
}
struct Entry {
    registration: String,
    key: String,
    label: String,
    tip: String,
    hwnd: isize,
    pid: u32,
    uid: u32,
    version: u32,
    msg: u32,
    hidden: bool,
    image: Option<Image>,
}
impl Entry {
    fn alive(&self) -> bool {
        pid(self.hwnd as HWND) == self.pid
    }
    fn new(v: &Update, reg: String, used: &[Entry]) -> Self {
        let (path, app) = shell::identity(v.pid);
        let name = Path::new(&path)
            .file_stem()
            .and_then(|s| s.to_str())
            .unwrap_or("后台应用");
        let label = match name.to_lowercase().as_str() {
            "thunder" => "迅雷",
            "cloudmusic" => "网易云音乐",
            "clash-verge" => "Clash Verge",
            "wechat" | "weixin" => "微信",
            "gameviewer" => "网易UU远程",
            "hpaudioswitch" => "HP 音频",
            "flow.launcher" => "Flow",
            "quarkclouddrive" => "夸克网盘",
            "explorer" => "",
            _ => name,
        };
        let id = if !app.is_empty() {
            &app
        } else if !path.is_empty() {
            &path
        } else {
            name
        };
        let src = if !v.guid.is_empty() {
            v.guid.clone()
        } else {
            format!("{}|{}", id.to_uppercase(), v.uid)
        };
        let root = format!("{:X}", Sha256::digest(src.as_bytes()))[..32].to_owned();
        let mut key = root.clone();
        let mut i = 2;
        while used.iter().any(|e| e.key == key) {
            key = format!("{root}-{i}");
            i += 1;
        }
        Self {
            registration: reg,
            key,
            label: label.into(),
            tip: String::new(),
            hwnd: v.hwnd,
            pid: v.pid,
            uid: v.uid,
            version: 0,
            msg: 0,
            hidden: false,
            image: None,
        }
    }
}
pub struct Tray {
    bridge: Bridge,
    entries: Vec<Entry>,
    pub layout: TrayLayout,
    dir: PathBuf,
}
impl Tray {
    pub fn start(hwnd: HWND, message: u32, dir: &Path) -> Option<Self> {
        Some(Self {
            bridge: Bridge::new(hwnd, message)?,
            entries: vec![],
            layout: TrayLayout::load(dir),
            dir: dir.into(),
        })
    }
    pub fn request(&self) {
        unsafe {
            PostMessageW(self.bridge.hwnd as HWND, RELOAD, 0, 0);
        }
    }
    pub fn available(&self) -> bool {
        self.bridge
            .thread
            .as_ref()
            .is_some_and(|t| !t.is_finished())
    }
    fn apply(&mut self, v: Update) {
        let reg = if v.guid.is_empty() {
            format!("{}:{}:{}", v.pid, v.hwnd, v.uid)
        } else {
            v.guid.clone()
        };
        let mut index = self.entries.iter().position(|e| e.registration == reg);
        if v.op == NIM_DELETE {
            if let Some(n) = index
                && self.entries[n].pid == v.pid
            {
                self.entries.remove(n);
            }
            return;
        }
        if let Some(n) = index {
            let old = &self.entries[n];
            if old.pid != v.pid || old.hwnd != v.hwnd || old.uid != v.uid {
                if v.op != NIM_ADD {
                    return;
                }
                self.entries.remove(n);
                index = None;
            }
        }
        if v.op == NIM_SETVERSION {
            if let Some(n) = index
                && v.version <= 4
            {
                self.entries[n].version = v.version
            }
            return;
        }
        let entry = if let Some(n) = index {
            &mut self.entries[n]
        } else {
            if self.entries.len() >= 256 || pid(v.hwnd as HWND) != v.pid {
                return;
            }
            self.entries.push(Entry::new(&v, reg, &self.entries));
            self.entries.last_mut().unwrap()
        };
        if (WM_USER..=0xffff).contains(&v.msg) {
            entry.msg = v.msg
        }
        if let Some(text) = v.tip {
            entry.tip = text
        }
        if let Some(hidden) = v.hidden {
            entry.hidden = hidden
        }
        if let Some(img) = v.image
            && img.data.as_chunks::<4>().0.iter().any(|p| p[3] >= 50)
        {
            entry.image = Some(img)
        }
    }
    pub fn snapshot(&mut self) -> Vec<TrayItem> {
        self.entries.retain(Entry::alive);
        while let Ok(v) = self.bridge.receiver.try_recv() {
            self.apply(v)
        }
        let keys = self
            .entries
            .iter()
            .filter(|e| !e.hidden && e.image.is_some() && e.msg != 0)
            .map(|e| e.key.clone())
            .collect::<Vec<_>>();
        self.layout
            .order(&keys)
            .into_iter()
            .take(200)
            .filter_map(|key| {
                let e = self.entries.iter().find(|e| e.key == key)?;
                let label = if !e.label.is_empty() {
                    &e.label
                } else if e.tip.starts_with("安全删除") {
                    "安全删除"
                } else if !e.tip.is_empty() {
                    &e.tip
                } else {
                    "系统"
                };
                Some(TrayItem {
                    pinned: self.layout.pinned.contains(&key),
                    key,
                    label: label.into(),
                    tooltip: if e.tip.is_empty() {
                        label.into()
                    } else {
                        e.tip.clone()
                    },
                    icon: e.image.clone()?,
                })
            })
            .collect()
    }
    pub fn pin(&mut self, key: Option<&str>) -> bool {
        if let Some(k) = key {
            if !self.entries.iter().any(|e| e.key == k && e.alive()) || !self.layout.toggle(k) {
                return false;
            }
        } else {
            self.layout.pinned.clear()
        }
        self.layout.save(&self.dir).is_ok()
    }
    pub fn move_item(&mut self, items: &[TrayItem], i: usize, j: usize) -> bool {
        if i == j || i >= items.len() || j >= items.len() {
            return false;
        }
        let keys: Vec<_> = items.iter().map(|t| t.key.clone()).collect();
        let before = keys
            .get(if i < j { j + 1 } else { j })
            .map_or("", String::as_str);
        self.layout.move_before(&keys[i], before, &keys);
        self.layout.save(&self.dir).is_ok()
    }
    pub fn menu_visible(&self, key: &str, pt: POINT) -> bool {
        let Some(e) = self.entries.iter().find(|e| e.key == key && e.alive()) else {
            return false;
        };
        unsafe {
            let mut info = GUITHREADINFO {
                cbSize: size_of::<GUITHREADINFO>() as u32,
                ..Default::default()
            };
            if GetGUIThreadInfo(
                GetWindowThreadProcessId(e.hwnd as HWND, null_mut()),
                &mut info,
            ) != 0
                && (!info.hwndMenuOwner.is_null() || info.flags & 0x14 != 0)
            {
                return true;
            }
            for w in all_windows() {
                if pid(w) == e.pid
                    && IsWindowVisible(w) != 0
                    && GetWindowLongW(w, GWL_STYLE) as u32 & WS_POPUP != 0
                    && let Some(b) = visibility::frame(w)
                    && Bounds::new(b.left - 64, b.top - 64, b.w() + 128, b.h() + 128).contains(pt)
                {
                    return true;
                }
            }
        }
        false
    }
    pub fn click(&self, key: &str, btn: Button, pt: POINT) -> bool {
        let Some(e) = self
            .entries
            .iter()
            .find(|e| e.key == key && e.alive() && !e.hidden && e.msg != 0)
        else {
            return false;
        };
        unsafe {
            AllowSetForegroundWindow(e.pid);
        }
        let dispatch = |msg| {
            let (w, l) = pack(e.version, e.uid, msg, pt);
            e.alive() && unsafe { PostMessageW(e.hwnd as HWND, e.msg, w, l) != 0 }
        };
        match btn {
            Button::Left | Button::Double => {
                dispatch(if btn == Button::Double {
                    WM_LBUTTONDBLCLK
                } else {
                    WM_LBUTTONDOWN
                }) && dispatch(WM_LBUTTONUP)
                    && (e.version < 3 || dispatch(WM_USER))
            }
            Button::Middle => dispatch(WM_MBUTTONDOWN) && dispatch(WM_MBUTTONUP),
            Button::Right => {
                dispatch(WM_RBUTTONDOWN)
                    && dispatch(WM_RBUTTONUP)
                    && (e.version < 3 || dispatch(WM_CONTEXTMENU))
            }
        }
    }
}
fn pack(version: u32, uid: u32, msg: u32, p: POINT) -> (usize, isize) {
    if version == 4 {
        (
            ((p.x as u16 as u32) | ((p.y as u32) << 16)) as usize,
            ((uid << 16) | msg) as isize,
        )
    } else {
        (uid as usize, msg as isize)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn tray_wire_format_and_coordinates() {
        let mut data = [0u8; 960];
        data[20] = 13;
        data[24..28].copy_from_slice(&0x401u32.to_le_bytes());
        data[32..34].copy_from_slice(&0x6587u16.to_le_bytes());
        data[288] = 1;
        data[292] = 1;
        let event = decode(&data).unwrap();
        assert_eq!(event.msg, 0x401);
        assert_eq!(event.tip.as_deref(), Some("文"));
        assert_eq!(event.hidden, Some(true));
        assert!(decode(&data[..31]).is_none());
        assert_eq!(
            pack(4, 7, 0x205, POINT { x: -1, y: 100 }),
            (0x64ffff, 0x70205)
        );
        assert_eq!(pack(3, 7, 0x205, POINT { x: -1, y: 100 }), (7, 0x205));
    }
}
