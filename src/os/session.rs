//! The original named events and maintenance byte protocol make upgrades work
//! in either direction. Quit can only cross between copies at the same path.
use super::*;
use std::{sync::mpsc, thread, time::Duration};
use windows_sys::Win32::{Security::*, Storage::FileSystem::*, System::Pipes::*};
const NAME: &str = r"Local\Cove.Desktop.0";
const SIGNALS: [&str; 4] = ["Settings", "Controls", "Tray", "Restore"];
pub struct Instance {
    mutex: Handle,
    events: Vec<Handle>,
}
impl Drop for Instance {
    fn drop(&mut self) {
        unsafe {
            ReleaseMutex(self.mutex.0);
        }
    }
}
pub enum Request {
    Settings,
    Controls,
    Tray,
    Restore(Option<mpsc::SyncSender<u8>>),
    Quit,
}
impl Instance {
    pub fn acquire() -> std::io::Result<Option<Self>> {
        unsafe {
            SetLastError(0);
            let mutex = Handle::new(CreateMutexW(null(), 1, wide(NAME).as_ptr()))
                .ok_or_else(std::io::Error::last_os_error)?;
            if GetLastError() == ERROR_ALREADY_EXISTS {
                return Ok(None);
            }
            let mut inst = Self {
                mutex,
                events: Vec::new(),
            };
            for suffix in SIGNALS {
                let h = CreateEventW(null(), 0, 0, wide(format!("{NAME}.{suffix}")).as_ptr());
                inst.events
                    .push(Handle::new(h).ok_or_else(std::io::Error::last_os_error)?);
            }
            Ok(Some(inst))
        }
    }
    pub fn handles(&self) -> Vec<HANDLE> {
        self.events.iter().map(|e| e.0).collect()
    }
    pub fn signal(index: usize) -> Request {
        match index {
            1 => Request::Controls,
            2 => Request::Tray,
            3 => Request::Restore(None),
            _ => Request::Settings,
        }
    }
}
pub fn notify(mode: &str) -> i32 {
    if matches!(mode, "--restore-taskbar" | "--quit") {
        return request(mode == "--quit").unwrap_or(3);
    }
    if mode == "--startup" {
        return 0;
    }
    let suffix = match mode {
        "--controls" => "Controls",
        "--tray" => "Tray",
        _ => "Settings",
    };
    if let Some(h) = Handle::new(unsafe {
        OpenEventW(
            EVENT_MODIFY_STATE,
            0,
            wide(format!("{NAME}.{suffix}")).as_ptr(),
        )
    }) {
        unsafe {
            SetEvent(h.0);
        }
    }
    0
}

fn pipe() -> Vec<u16> {
    wide(format!(
        r"\\.\pipe\Cove.Desktop.Maintenance.{}",
        session_id(std::process::id()).unwrap_or(0)
    ))
}
fn user(process: HANDLE) -> Option<Vec<usize>> {
    unsafe {
        let mut token = null_mut();
        if OpenProcessToken(process, TOKEN_QUERY, &mut token) == 0 {
            return None;
        }
        let token = Handle::new(token)?;
        let mut buf = vec![0usize; 128];
        let mut n = 0;
        if GetTokenInformation(
            token.0,
            TokenUser,
            buf.as_mut_ptr().cast(),
            std::mem::size_of_val(buf.as_slice()) as u32,
            &mut n,
        ) == 0
        {
            return None;
        }
        Some(buf)
    }
}
fn peer(id: u32) -> Option<Handle> {
    if id == 0 || id == std::process::id() || session_id(id)? != session_id(std::process::id())? {
        return None;
    }
    let p = Handle::process(id, PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE)?;
    let remote = user(p.0)?;
    let me = user(unsafe { GetCurrentProcess() })?;
    unsafe {
        let left = &*remote.as_ptr().cast::<TOKEN_USER>();
        let right = &*me.as_ptr().cast::<TOKEN_USER>();
        (EqualSid(left.User.Sid, right.User.Sid) != 0).then_some(p)
    }
}
fn read(h: HANDLE, timeout: u64) -> Option<u8> {
    let start = now();
    unsafe {
        loop {
            let mut n = 0;
            if PeekNamedPipe(h, null_mut(), 0, null_mut(), &mut n, null_mut()) == 0 {
                return None;
            }
            if n > 0 {
                let mut b = 0;
                return (ReadFile(h, &mut b, 1, &mut n, null_mut()) != 0 && n == 1).then_some(b);
            }
            if now() - start > timeout {
                return None;
            }
            thread::sleep(Duration::from_millis(12));
        }
    }
}
fn write(h: HANDLE, byte: u8) -> bool {
    let mut n = 0;
    unsafe { WriteFile(h, &byte, 1, &mut n, null_mut()) != 0 && n == 1 }
}
fn request(quit: bool) -> Option<i32> {
    let name = pipe();
    let start = now();
    unsafe {
        let h = loop {
            let file = CreateFileW(
                name.as_ptr(),
                GENERIC_READ | GENERIC_WRITE,
                0,
                null(),
                OPEN_EXISTING,
                SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION,
                null_mut(),
            );
            if let Some(h) = Handle::new(file) {
                break h;
            }
            if now() - start > 5000 {
                return None;
            }
            thread::sleep(Duration::from_millis(50));
        };
        let mut id = 0;
        if GetNamedPipeServerProcessId(h.0, &mut id) == 0 {
            return None;
        }
        let proc = peer(id)?;
        if quit {
            if !same_process_file(proc.0) {
                return Some(0);
            }
            if !write(h.0, 2) || WaitForSingleObject(proc.0, 15000) != WAIT_OBJECT_0 {
                return None;
            }
            return Some(i32::from(!taskbar::released(&crate::config::home())));
        }
        if !write(h.0, 1) {
            return None;
        }
        read(h.0, 10000).map(i32::from)
    }
}
pub fn listen(publish: impl Fn(Request) -> bool + Send + 'static) {
    thread::spawn(move || unsafe {
        let name = pipe();
        loop {
            let h = CreateNamedPipeW(
                name.as_ptr(),
                PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE,
                PIPE_TYPE_BYTE | PIPE_REJECT_REMOTE_CLIENTS,
                1,
                16,
                16,
                3000,
                null(),
            );
            let Some(h) = Handle::new(h) else {
                thread::sleep(Duration::from_millis(600));
                continue;
            };
            if ConnectNamedPipe(h.0, null_mut()) == 0 && GetLastError() != ERROR_PIPE_CONNECTED {
                continue;
            }
            let mut id = 0;
            if GetNamedPipeClientProcessId(h.0, &mut id) == 0 {
                continue;
            }
            let Some(client) = peer(id) else { continue };
            let response = match read(h.0, 5000) {
                Some(2) if same_process_file(client.0) => {
                    publish(Request::Quit);
                    return;
                }
                Some(1) => {
                    let (tx, rx) = mpsc::sync_channel(1);
                    if !publish(Request::Restore(Some(tx))) {
                        return;
                    }
                    rx.recv_timeout(Duration::from_secs(9)).unwrap_or(3)
                }
                _ => 2,
            };
            if write(h.0, response) {
                FlushFileBuffers(h.0);
            }
            DisconnectNamedPipe(h.0);
        }
    });
}
