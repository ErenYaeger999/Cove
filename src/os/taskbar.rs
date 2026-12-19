//! A separate child owns the lease. The main window must be painted before acquire.
//! Capture visible Explorer taskbars durably before hiding any of them.
use super::*;
use crate::config;
use serde::{Deserialize, Serialize};
use std::{
    collections::HashSet,
    fs, io,
    os::windows::{io::AsRawHandle, process::CommandExt},
    path::Path,
    process::{Child, Command},
    time::Duration,
};
use windows_sys::Win32::UI::Shell::*;

const OWNER: &str = r"Local\Cove.Taskbar.Owner.1";
const CAP: usize = 1024 * 1024;
#[derive(Clone, Copy, Debug, Eq, Hash, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Bar {
    handle: isize,
    process: u32,
}
impl Bar {
    fn shown(self) -> bool {
        unsafe { IsWindowVisible(self.handle as HWND) != 0 }
    }
}
pub fn explorer_tray() -> HWND {
    bars(false).first().map_or(null_mut(), |b| b.handle as HWND)
}
fn bars(all: bool) -> Vec<Bar> {
    let shell = pid(unsafe { GetShellWindow() });
    let mut out = vec![];
    if shell == 0 {
        return out;
    }
    for name in ["Shell_TrayWnd", "Shell_SecondaryTrayWnd"] {
        let class = wide(name);
        let mut prev = null_mut();
        for _ in 0..128 {
            prev = unsafe { FindWindowExW(null_mut(), prev, class.as_ptr(), null()) };
            if prev.is_null() {
                break;
            }
            if pid(prev) == shell {
                out.push(Bar {
                    handle: prev as isize,
                    process: shell,
                })
            }
        }
        if !all {
            break;
        }
    }
    out
}
pub fn bottom_height(screen: Bounds, all: bool, hidden: bool) -> i32 {
    for bar in bars(all) {
        let mut r = RECT::default();
        if bar.shown() == hidden || unsafe { GetWindowRect(bar.handle as HWND, &mut r) } == 0 {
            continue;
        }
        if r.left == screen.left
            && r.right == screen.right
            && r.bottom == screen.bottom
            && r.top > screen.top + screen.h() / 2
            && r.top < screen.bottom
        {
            return r.bottom - r.top;
        }
    }
    0
}
fn auto_hide(legacy: Option<bool>) -> Option<bool> {
    let hwnd = explorer_tray();
    if hwnd.is_null() {
        return None;
    }
    let mut data = APPBARDATA {
        cbSize: size_of::<APPBARDATA>() as u32,
        hWnd: hwnd,
        ..Default::default()
    };
    unsafe {
        if let Some(value) = legacy {
            data.lParam = value as isize;
            SHAppBarMessage(ABM_SETSTATE, &mut data);
        }
        Some(SHAppBarMessage(ABM_GETSTATE, &mut data) & ABS_AUTOHIDE as usize != 0)
    }
}
#[derive(Serialize, Deserialize, Debug)]
#[serde(rename_all = "PascalCase")]
struct Record {
    all_screens: bool,
    auto_hide: bool,
    visible: Vec<Bar>,
    #[serde(default)]
    owner: String,
    #[serde(default)]
    visibility_only: bool,
}
fn record_file(dir: &Path) -> PathBuf {
    dir.join(format!(
        "taskbar-{}.json",
        session_id(std::process::id()).unwrap_or(0)
    ))
}
fn read(file: &Path) -> io::Result<Option<Record>> {
    match config::read::<Record>(file, CAP) {
        Ok(v) if v.visible.iter().all(|b| b.handle != 0 && b.process != 0) => Ok(Some(v)),
        Ok(_) => Err(io::ErrorKind::InvalidData.into()),
        Err(e) if e.kind() == io::ErrorKind::NotFound => Ok(None),
        Err(e) => Err(e),
    }
}
impl Record {
    fn mine(&self, file: &Path) -> bool {
        read(file).is_ok_and(|r| r.is_none_or(|r| r.owner == self.owner))
    }
    fn save(&self, file: &Path) -> bool {
        self.mine(file) && config::save(file, self, CAP).is_ok()
    }
    fn restore(&self, file: &Path) -> bool {
        if !self.mine(file) {
            return false;
        }
        for _ in 0..12 {
            let mut pending = false;
            for b in bars(self.all_screens) {
                if self.visible.contains(&b) && !b.shown() && pid(b.handle as HWND) == b.process {
                    unsafe {
                        ShowWindowAsync(b.handle as HWND, SW_SHOWNOACTIVATE);
                    }
                    pending = true;
                }
            }
            // Only records written by pre-0.6 releases ever changed this setting.
            let ready = self.visibility_only
                || auto_hide(None).is_some_and(|old| {
                    old == self.auto_hide || auto_hide(Some(self.auto_hide)) == Some(self.auto_hide)
                });
            if !pending && ready {
                return self.mine(file)
                    && fs::remove_file(file).is_ok()
                    && matches!(read(file), Ok(None));
            }
            std::thread::sleep(Duration::from_millis(100));
        }
        false
    }
    fn track(&mut self, bar: Bar, ignored: &HashSet<Bar>, file: &Path) -> bool {
        if ignored.contains(&bar) {
            return false;
        }
        if !self.visible.contains(&bar) {
            self.visible.push(bar);
            if !self.save(file) {
                self.visible.pop();
                return false;
            }
        }
        true
    }
    fn hide(&mut self, ignored: &HashSet<Bar>, file: &Path) -> bool {
        let current = bars(self.all_screens);
        let mut done = !current.is_empty();
        for b in current {
            if b.shown() && !ignored.contains(&b) {
                if !self.track(b, ignored, file) {
                    return false;
                }
                if pid(b.handle as HWND) == b.process {
                    unsafe {
                        ShowWindowAsync(b.handle as HWND, SW_HIDE);
                    }
                }
                done = false;
            }
        }
        done
    }
}
fn exclusive(work: impl FnOnce() -> bool) -> bool {
    unsafe {
        let Some(m) = Handle::new(CreateMutexW(null(), 0, wide(OWNER).as_ptr())) else {
            return false;
        };
        if !matches!(
            WaitForSingleObject(m.0, 3200),
            WAIT_OBJECT_0 | WAIT_ABANDONED
        ) {
            return false;
        }
        let ok = work();
        ReleaseMutex(m.0);
        ok
    }
}
fn recover_owned(file: &Path) -> bool {
    read(file).is_ok_and(|r| r.is_none_or(|snapshot| snapshot.restore(file)))
}
pub fn recover(dir: &Path) -> bool {
    exclusive(|| recover_owned(&record_file(dir)))
}
pub fn released(dir: &Path) -> bool {
    exclusive(|| matches!(read(&record_file(dir)), Ok(None)))
}
pub fn restore_preference(dir: &Path, restored: bool) -> i32 {
    let path = dir.join("desktop.json");
    let saved = match config::read::<config::Options>(&path, config::OPTIONS_LIMIT) {
        Ok(mut opt) if opt.hide_taskbar => {
            opt.hide_taskbar = false;
            opt.save(dir).is_ok()
                && config::read::<config::Options>(&path, config::OPTIONS_LIMIT)
                    .is_ok_and(|o| !o.hide_taskbar)
        }
        Ok(_) => true,
        Err(e) => e.kind() == io::ErrorKind::NotFound,
    };
    i32::from(!restored) + 4 * i32::from(!saved)
}
struct Watch {
    child: Child,
    stop: Handle,
    all: bool,
}
#[derive(Default)]
pub struct Lease {
    watch: Option<Watch>,
}
impl Lease {
    pub fn running(&self) -> bool {
        self.watch.as_ref().is_some_and(|w| unsafe {
            WaitForSingleObject(w.child.as_raw_handle(), 0) == WAIT_TIMEOUT
                && WaitForSingleObject(w.stop.0, 0) == WAIT_TIMEOUT
        })
    }
    pub fn lost(&self) -> bool {
        self.watch.is_some() && !self.running()
    }
    pub fn acquire(&mut self, all: bool) -> bool {
        if self.running() && self.watch.as_ref().is_some_and(|w| w.all == all) {
            return true;
        }
        if !self.release() {
            return false;
        }
        let Ok(guid) = (unsafe { windows::Win32::System::Com::CoCreateGuid() }) else {
            return false;
        };
        let token = format!("{guid:?}").replace(['-', '{', '}'], "");
        if !valid_token(&token) {
            return false;
        }
        let name = format!(r"Local\Cove.Restore.{token}");
        let Some(ready) = Handle::new(unsafe { CreateEventW(null(), 1, 0, wide(&name).as_ptr()) })
        else {
            return false;
        };
        let Some(stop) = Handle::new(unsafe {
            CreateEventW(null(), 1, 0, wide(format!("{name}.Stop")).as_ptr())
        }) else {
            return false;
        };
        let Ok(path) = std::env::current_exe() else {
            return false;
        };
        let Ok(child) = Command::new(path)
            .args([
                "--taskbar-guard",
                &std::process::id().to_string(),
                &token,
                if all { "all" } else { "primary" },
            ])
            .creation_flags(CREATE_NO_WINDOW)
            .spawn()
        else {
            return false;
        };
        let handles = [child.as_raw_handle(), ready.0];
        self.watch = Some(Watch { child, stop, all });
        if unsafe { WaitForMultipleObjects(2, handles.as_ptr(), 0, 7500) } == WAIT_OBJECT_0 + 1
            && self.running()
        {
            return true;
        }
        self.release();
        false
    }
    pub fn release(&mut self) -> bool {
        let Some(w) = &mut self.watch else {
            return true;
        };
        unsafe {
            SetEvent(w.stop.0);
            if WaitForSingleObject(w.child.as_raw_handle(), 4200) != WAIT_OBJECT_0 {
                return false;
            }
        }
        let _ = w.child.wait();
        self.watch = None;
        recover(&config::home())
    }
}
impl Drop for Lease {
    fn drop(&mut self) {
        self.release();
    }
}
fn valid_token(token: &str) -> bool {
    token.len() == 32 && token.bytes().all(|b| b.is_ascii_hexdigit())
}
pub fn watch(parent: u32, token: &str, all: bool) -> i32 {
    if !valid_token(token)
        || session_id(parent) != session_id(std::process::id())
        || parent == std::process::id()
    {
        return 2;
    }
    let Some(process) = Handle::process(
        parent,
        PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE,
    ) else {
        return 2;
    };
    if !same_process_file(process.0) {
        return 2;
    }
    let name = format!(r"Local\Cove.Restore.{token}");
    let Some(ready) =
        Handle::new(unsafe { OpenEventW(EVENT_MODIFY_STATE, 0, wide(&name).as_ptr()) })
    else {
        return 2;
    };
    let Some(stop) = Handle::new(unsafe {
        OpenEventW(
            SYNCHRONIZATION_SYNCHRONIZE,
            0,
            wide(format!("{name}.Stop")).as_ptr(),
        )
    }) else {
        return 2;
    };
    let signals = [stop.0, process.0];
    let stopped =
        |ms| unsafe { WaitForMultipleObjects(2, signals.as_ptr(), 0, ms) != WAIT_TIMEOUT };
    if stopped(0) {
        return 0;
    }
    let file = record_file(&config::home());
    let owner = format!(
        "{}-{}-{}-{}-{}",
        &token[..8],
        &token[8..12],
        &token[12..16],
        &token[16..20],
        &token[20..]
    );
    let success = exclusive(|| {
        if !recover_owned(&file) || stopped(0) {
            return false;
        }
        let Some(initial) = auto_hide(None) else {
            return false;
        };
        let current = bars(all);
        if current.is_empty() {
            return false;
        }
        let (visible, ignored): (Vec<_>, Vec<_>) = current.into_iter().partition(|b| b.shown());
        let ignored = ignored.into_iter().collect::<HashSet<_>>();
        let mut record = Record {
            all_screens: all,
            auto_hide: initial,
            visible,
            owner,
            visibility_only: true,
        };
        if !record.save(&file) {
            return false;
        }
        let mut success = false;
        for _ in 0..48 {
            if stopped(0) {
                break;
            }
            if record.hide(&ignored, &file) {
                success = unsafe { SetEvent(ready.0) != 0 };
                if success {
                    while !stopped(1800) {
                        record.hide(&ignored, &file);
                    }
                }
                break;
            }
            if stopped(50) {
                break;
            }
        }
        record.restore(&file) && success
    });
    if success { 0 } else { 1 }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn old_taskbar_records_and_settings_survive_upgrade() {
        let dir =
            std::env::temp_dir().join(format!("Cove-upgrade-{}-{}", std::process::id(), now()));
        fs::create_dir(&dir).unwrap();
        let file = record_file(&dir);
        fs::write(
            &file,
            br#"{"AllScreens":true,"AutoHide":false,"Visible":[{"Handle":120,"Process":88}]}"#,
        )
        .unwrap();
        let record = read(&file).unwrap().unwrap();
        assert_eq!(
            record.visible,
            [Bar {
                handle: 120,
                process: 88
            }]
        );
        assert!(!record.visibility_only && record.owner.is_empty());
        let desktop = dir.join("desktop.json");
        fs::write(
            &desktop,
            br#"{"HideTaskbar":true,"Material":2,"Future":17}"#,
        )
        .unwrap();
        assert_eq!(restore_preference(&dir, true), 0);
        let saved = config::read::<serde_json::Value>(&desktop, config::OPTIONS_LIMIT).unwrap();
        assert_eq!(saved["HideTaskbar"], false);
        assert_eq!(saved["Future"], 17);
        assert_eq!(saved["Material"], 2);
        // Never call restore() against real Explorer windows in this fixture.
        fs::remove_file(desktop).unwrap();
        fs::remove_file(file).unwrap();
        fs::remove_dir(dir).unwrap();
    }
    #[test]
    fn recovery_does_not_overwrite_a_different_owner() {
        let dir = std::env::temp_dir().join(format!("Cove-guard-{}-{}", std::process::id(), now()));
        let file = record_file(&dir);
        let a = Bar {
            handle: 1,
            process: 2,
        };
        let mut state = Record {
            all_screens: true,
            auto_hide: false,
            visible: vec![],
            owner: "one".into(),
            visibility_only: true,
        };
        assert!(state.save(&file));
        assert!(!state.track(a, &HashSet::from([a]), &file));
        assert!(state.track(a, &HashSet::new(), &file));
        assert_eq!(read(&file).unwrap().unwrap().visible, vec![a]);
        state.owner = "two".into();
        assert!(!state.save(&file));
        assert!(!state.restore(&file));
        let desktop = dir.join("desktop.json");
        fs::write(&desktop, "broken").unwrap();
        assert_eq!(restore_preference(&dir, false), 5);
        assert_eq!(fs::read_to_string(&desktop).unwrap(), "broken");
        fs::remove_file(desktop).unwrap();
        fs::remove_file(file).unwrap();
        fs::remove_dir(dir).unwrap();
    }
}
