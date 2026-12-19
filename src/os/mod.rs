//! OS handles are owned on their creating thread. Only plain data crosses the message queue.
use std::{
    ffi::OsStr,
    mem::size_of,
    os::windows::ffi::OsStrExt,
    path::PathBuf,
    ptr::{null, null_mut},
};
use windows_sys::Win32::{
    Foundation::*,
    Graphics::{Dwm::*, Gdi::*},
    System::{Registry::*, Threading::*},
    UI::{HiDpi::*, Shell::ShellExecuteW, WindowsAndMessaging::*},
};
pub mod visibility;

pub fn wide(s: impl AsRef<OsStr>) -> Vec<u16> {
    s.as_ref().encode_wide().chain([0]).collect()
}
pub fn string(buf: &[u16]) -> String {
    String::from_utf16_lossy(&buf[..buf.iter().position(|&u| u == 0).unwrap_or(buf.len())])
}
pub fn copy_str(buf: &mut [u16], s: &str) {
    let mut i = 0;
    for c in s.chars() {
        if i + c.len_utf16() >= buf.len() {
            break;
        }
        i += c.encode_utf16(&mut buf[i..]).len();
    }
    if i < buf.len() {
        buf[i] = 0;
    }
}
pub fn now() -> u64 {
    // GetTickCount64 can advance by 15.6 ms at a time. Use the monotonic
    // performance counter for frame scheduling without changing timer resolution.
    use std::{sync::OnceLock, time::Instant};
    static ORIGIN: OnceLock<(u64, Instant)> = OnceLock::new();
    let (base, start) = ORIGIN.get_or_init(|| {
        (
            unsafe { windows_sys::Win32::System::SystemInformation::GetTickCount64() },
            Instant::now(),
        )
    });
    base + start.elapsed().as_millis() as u64
}
pub fn cursor() -> POINT {
    unsafe {
        let mut p = POINT::default();
        GetCursorPos(&mut p);
        p
    }
}
pub fn key(vk: u16) -> bool {
    unsafe { windows_sys::Win32::UI::Input::KeyboardAndMouse::GetAsyncKeyState(vk.into()) < 0 }
}
pub fn open(owner: HWND, target: impl AsRef<OsStr>) -> bool {
    unsafe {
        ShellExecuteW(
            owner,
            null(),
            wide(target).as_ptr(),
            null(),
            null(),
            SW_SHOWNORMAL,
        ) as isize
            > 32
    }
}
pub fn message(owner: HWND, s: &str) {
    unsafe {
        MessageBoxW(
            owner,
            wide(s).as_ptr(),
            wide("Cove").as_ptr(),
            MB_OK | MB_ICONINFORMATION | MB_SETFOREGROUND,
        );
    }
}
pub fn confirm(owner: HWND, s: &str) -> bool {
    unsafe {
        MessageBoxW(
            owner,
            wide(s).as_ptr(),
            wide("Cove").as_ptr(),
            MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2 | MB_SETFOREGROUND,
        ) == IDYES
    }
}
pub fn pid(hwnd: HWND) -> u32 {
    unsafe {
        let mut id = 0;
        GetWindowThreadProcessId(hwnd, &mut id);
        id
    }
}
pub fn class(hwnd: HWND) -> String {
    unsafe {
        let mut buf = [0; 256];
        let n = GetClassNameW(hwnd, buf.as_mut_ptr(), buf.len() as i32);
        string(&buf[..n.max(0) as usize])
    }
}

pub fn visible(hwnd: HWND) -> bool {
    unsafe {
        if IsWindowVisible(hwnd) == 0 {
            return false;
        }
        let mut cloaked = 0u32;
        DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED as u32, (&raw mut cloaked).cast(), 4) < 0
            || cloaked == 0
    }
}
pub fn all_windows() -> Vec<HWND> {
    unsafe extern "system" fn collect(hwnd: HWND, data: LPARAM) -> i32 {
        unsafe { (*(data as *mut Vec<HWND>)).push(hwnd) };
        1
    }
    let mut list = Vec::new();
    unsafe {
        EnumWindows(Some(collect), (&raw mut list) as isize);
    }
    list
}
pub struct Handle(pub HANDLE);
impl Handle {
    pub fn new(h: HANDLE) -> Option<Self> {
        if h.is_null() || h == INVALID_HANDLE_VALUE {
            None
        } else {
            Some(Self(h))
        }
    }
    pub fn process(pid: u32, access: u32) -> Option<Self> {
        unsafe { Self::new(OpenProcess(access, 0, pid)) }
    }
}
impl Drop for Handle {
    fn drop(&mut self) {
        unsafe {
            CloseHandle(self.0);
        }
    }
}
pub fn image_path(h: HANDLE) -> Option<PathBuf> {
    use std::os::windows::ffi::OsStringExt;
    let mut buf = vec![0u16; 32768];
    let mut n = buf.len() as u32;
    if unsafe { QueryFullProcessImageNameW(h, 0, buf.as_mut_ptr(), &mut n) } == 0 {
        return None;
    }
    Some(std::ffi::OsString::from_wide(&buf[..n as usize]).into())
}
pub fn exe(pid: u32) -> Option<PathBuf> {
    let p = Handle::process(pid, PROCESS_QUERY_LIMITED_INFORMATION)?;
    image_path(p.0)
}

pub struct Apartment;
impl Apartment {
    pub fn init(sta: bool) -> windows::core::Result<Self> {
        use windows::Win32::System::WinRT::*;
        unsafe {
            RoInitialize(if sta {
                RO_INIT_SINGLETHREADED
            } else {
                RO_INIT_MULTITHREADED
            })?
        };
        Ok(Self)
    }
}
impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe { windows::Win32::System::WinRT::RoUninitialize() }
    }
}

pub fn registry(path: &str, key: &str, kind: u32) -> Option<Vec<u8>> {
    let (path, key) = (wide(path), wide(key));
    let mut len = 0;
    unsafe {
        if RegGetValueW(
            HKEY_CURRENT_USER,
            path.as_ptr(),
            key.as_ptr(),
            kind,
            null_mut(),
            null_mut(),
            &mut len,
        ) != 0
            || len > 4 * 1024 * 1024
        {
            return None;
        }
        let mut v = vec![0u8; len as usize];
        if RegGetValueW(
            HKEY_CURRENT_USER,
            path.as_ptr(),
            key.as_ptr(),
            kind,
            null_mut(),
            v.as_mut_ptr().cast(),
            &mut len,
        ) != 0
        {
            return None;
        }
        v.truncate(len as usize);
        Some(v)
    }
}
pub fn reg_string(path: &str, key: &str) -> Option<String> {
    let bytes = registry(path, key, RRF_RT_REG_SZ)?;
    Some(string(
        &bytes
            .as_chunks::<2>()
            .0
            .iter()
            .map(|p| u16::from_le_bytes([p[0], p[1]]))
            .collect::<Vec<_>>(),
    ))
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Bounds {
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
}
impl From<RECT> for Bounds {
    fn from(r: RECT) -> Self {
        Self {
            left: r.left,
            top: r.top,
            right: r.right,
            bottom: r.bottom,
        }
    }
}
impl From<Bounds> for RECT {
    fn from(r: Bounds) -> Self {
        Self {
            left: r.left,
            top: r.top,
            right: r.right,
            bottom: r.bottom,
        }
    }
}
impl Bounds {
    pub fn new(x: i32, y: i32, w: i32, h: i32) -> Self {
        Self {
            left: x,
            top: y,
            right: x + w,
            bottom: y + h,
        }
    }
    pub fn w(self) -> i32 {
        self.right - self.left
    }
    pub fn h(self) -> i32 {
        self.bottom - self.top
    }
    pub fn contains(self, p: POINT) -> bool {
        p.x >= self.left && p.x < self.right && p.y >= self.top && p.y < self.bottom
    }
    pub fn overlaps(self, b: Self) -> bool {
        self.left < b.right && self.top < b.bottom && self.right > b.left && self.bottom > b.top
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct Screen {
    pub monitor: isize,
    pub bounds: Bounds,
    pub work: Bounds,
    pub primary: bool,
    pub scale: f32,
    pub device: String,
}
impl Screen {
    pub fn read(monitor: HMONITOR) -> Option<Self> {
        unsafe {
            let mut info = MONITORINFOEXW::default();
            info.monitorInfo.cbSize = size_of::<MONITORINFOEXW>() as u32;
            if GetMonitorInfoW(monitor, &mut info.monitorInfo) == 0 {
                return None;
            }
            let (mut x, mut y) = (96, 96);
            if GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, &mut x, &mut y) < 0 {
                x = 96
            }
            Some(Self {
                monitor: monitor as isize,
                bounds: info.monitorInfo.rcMonitor.into(),
                work: info.monitorInfo.rcWork.into(),
                primary: info.monitorInfo.dwFlags & 1 != 0,
                scale: x as f32 / 96.,
                device: string(&info.szDevice),
            })
        }
    }
    pub fn list(all: bool) -> Vec<Self> {
        unsafe extern "system" fn capture(h: HMONITOR, _: HDC, _: *mut RECT, data: LPARAM) -> i32 {
            if let Some(s) = Screen::read(h) {
                unsafe { (*(data as *mut Vec<Screen>)).push(s) }
            }
            1
        }
        let mut screens = Vec::<Screen>::new();
        unsafe {
            EnumDisplayMonitors(
                null_mut(),
                null(),
                Some(capture),
                (&raw mut screens) as isize,
            );
        }
        screens.retain(|s| s.primary || all);
        screens.sort_by_key(|s| (!s.primary, s.bounds.left, s.bounds.top));
        screens
    }
}
pub mod image;
pub mod media;
pub mod shell;
pub mod taskbar;

pub fn session_id(pid: u32) -> Option<u32> {
    let mut id = 0;
    (unsafe { windows_sys::Win32::System::RemoteDesktop::ProcessIdToSessionId(pid, &mut id) } != 0)
        .then_some(id)
}
pub fn same_process_file(h: HANDLE) -> bool {
    image_path(h)
        .zip(std::env::current_exe().ok())
        .is_some_and(|(a, b)| crate::apps::same(&a.to_string_lossy(), &b.to_string_lossy()))
}
pub mod session;

pub mod composite;
pub mod edges;

pub struct Native(pub HWND);
impl Native {
    pub fn register(name: &str, proc: WNDPROC, icon: HICON) -> windows::core::Result<()> {
        unsafe {
            let class_name = wide(name);
            let class = WNDCLASSW {
                lpfnWndProc: proc,
                lpszClassName: class_name.as_ptr(),
                hInstance: windows_sys::Win32::System::LibraryLoader::GetModuleHandleW(null()),
                hCursor: LoadCursorW(null_mut(), IDC_ARROW),
                hIcon: icon,
                style: CS_DBLCLKS,
                ..Default::default()
            };
            if RegisterClassW(&class) == 0 && GetLastError() != ERROR_CLASS_ALREADY_EXISTS {
                return Err(windows::core::Error::from_thread());
            }
            Ok(())
        }
    }
    pub fn create(
        class: &str,
        title: &str,
        style: u32,
        ex: u32,
        b: Bounds,
        owner: HWND,
    ) -> windows::core::Result<Self> {
        unsafe {
            let h = CreateWindowExW(
                ex,
                wide(class).as_ptr(),
                wide(title).as_ptr(),
                style,
                b.left,
                b.top,
                b.w(),
                b.h(),
                owner,
                null_mut(),
                windows_sys::Win32::System::LibraryLoader::GetModuleHandleW(null()),
                null(),
            );
            if h.is_null() {
                return Err(windows::core::Error::from_thread());
            }
            Ok(Self(h))
        }
    }
    pub fn hide(&self) {
        unsafe {
            if IsWindowVisible(self.0) != 0 {
                ShowWindow(self.0, SW_HIDE);
            }
        }
    }
}
impl Drop for Native {
    fn drop(&mut self) {
        unsafe {
            if pid(self.0) == std::process::id() {
                DestroyWindow(self.0);
            }
        }
    }
}
pub mod audio;
pub mod devices;
pub mod events;
pub mod files;
pub mod gestures;
pub mod light;
pub mod power;
pub mod release;
mod tint;
pub mod tray;
