//! Optional desktop gestures. Raw input is observed, never intercepted.
//! MSAA distinguishes the list background from an icon without reading its label.
use super::*;
use windows::Win32::{
    System::Variant::VARIANT,
    UI::Accessibility::{AccessibleObjectFromPoint, WindowFromAccessibleObject},
};
use windows_sys::Win32::UI::{
    Accessibility::ROLE_SYSTEM_LIST,
    Input::{KeyboardAndMouse::*, *},
};
pub fn busy() -> bool {
    [
        VK_LBUTTON,
        VK_RBUTTON,
        VK_MBUTTON,
        VK_XBUTTON1,
        VK_XBUTTON2,
        VK_SHIFT,
        VK_CONTROL,
        VK_MENU,
        VK_LWIN,
        VK_RWIN,
    ]
    .into_iter()
    .any(key)
}
fn chord(vk: u16, mut send: impl FnMut(&[INPUT]) -> u32) -> bool {
    let press = |vk, flags| INPUT {
        r#type: INPUT_KEYBOARD,
        Anonymous: INPUT_0 {
            ki: KEYBDINPUT {
                wVk: vk,
                dwFlags: flags,
                ..Default::default()
            },
        },
    };
    let keys = [
        press(VK_LWIN, 0),
        press(vk, 0),
        press(vk, KEYEVENTF_KEYUP),
        press(VK_LWIN, KEYEVENTF_KEYUP),
    ];
    match send(&keys) {
        4 => return true,
        2 => {
            send(&keys[2..]);
        }
        1 | 3 => {
            send(&keys[3..]);
        }
        _ => (),
    }
    false
}
pub fn shortcut(task_view: bool) -> bool {
    let vk = if task_view { VK_TAB } else { VK_D };
    !busy()
        && !key(vk)
        && chord(vk, |s| unsafe {
            SendInput(s.len() as u32, s.as_ptr(), size_of::<INPUT>() as i32)
        })
}
fn registered() -> Option<Option<HWND>> {
    let mut n = 0;
    let bytes = size_of::<RAWINPUTDEVICE>() as u32;
    unsafe {
        if GetRegisteredRawInputDevices(null_mut(), &mut n, bytes) == u32::MAX || n > 1024 {
            return None;
        }
        if n == 0 {
            return Some(None);
        }
        let mut list = vec![RAWINPUTDEVICE::default(); n as usize];
        if GetRegisteredRawInputDevices(list.as_mut_ptr(), &mut n, bytes) == u32::MAX {
            return None;
        }
        Some(
            list.iter()
                .find(|r| r.usUsagePage == 1 && r.usUsage == 2)
                .map(|r| r.hwndTarget),
        )
    }
}
fn register(hwnd: HWND, flags: u32) -> bool {
    let dev = RAWINPUTDEVICE {
        usUsagePage: 1,
        usUsage: 2,
        dwFlags: flags,
        hwndTarget: hwnd,
    };
    unsafe { RegisterRawInputDevices(&dev, 1, size_of::<RAWINPUTDEVICE>() as u32) != 0 }
}
pub struct Packet {
    p: POINT,
    time: u32,
    buttons: u16,
}
pub fn packet(lp: isize) -> Option<Packet> {
    unsafe {
        let mut raw = RAWINPUT::default();
        let mut bytes = size_of::<RAWINPUT>() as u32;
        let n = GetRawInputData(
            lp as HRAWINPUT,
            RID_INPUT,
            (&raw mut raw).cast(),
            &mut bytes,
            size_of::<RAWINPUTHEADER>() as u32,
        );
        if n != size_of::<RAWINPUT>() as u32 || raw.header.dwType != RIM_TYPEMOUSE {
            return None;
        }
        let pos = GetMessagePos();
        Some(Packet {
            p: POINT {
                x: pos as i16 as i32,
                y: (pos >> 16) as i16 as i32,
            },
            time: GetMessageTime() as u32,
            buttons: raw.data.mouse.Anonymous.Anonymous.usButtonFlags,
        })
    }
}
fn surface(p: POINT) -> Option<(isize, bool)> {
    unsafe {
        let h = WindowFromPoint(p);
        let shell = pid(GetShellWindow());
        if shell == 0 || pid(h) != shell {
            return None;
        }
        let name = class(h);
        let hidden = name != "SysListView32";
        let view = match name.as_str() {
            "SysListView32" => GetParent(h),
            "SHELLDLL_DefView" => h,
            "WorkerW" | "Progman" => {
                FindWindowExW(h, null_mut(), wide("SHELLDLL_DefView").as_ptr(), null())
            }
            _ => return None,
        };
        if pid(view) != shell || class(view) != "SHELLDLL_DefView" {
            return None;
        }
        let root = GetParent(view);
        if pid(root) != shell || !matches!(class(root).as_str(), "WorkerW" | "Progman") {
            return None;
        }
        if hidden {
            let list = FindWindowExW(view, null_mut(), wide("SysListView32").as_ptr(), null());
            if pid(list) != shell || IsWindowVisible(list) != 0 {
                return None;
            }
        }
        Some((h as isize, hidden))
    }
}
fn blank(p: POINT, expected: isize) -> Option<()> {
    let (h, hidden) = surface(p)?;
    if h != expected {
        return None;
    }
    if hidden {
        return Some(());
    }
    unsafe {
        let mut a = None;
        let mut child = VARIANT::default();
        AccessibleObjectFromPoint(
            windows::Win32::Foundation::POINT { x: p.x, y: p.y },
            &mut a,
            &mut child,
        )
        .ok()?;
        let a = a?;
        if i32::try_from(&child).ok()? != 0
            || u32::try_from(&a.get_accRole(&child).ok()?).ok()? != ROLE_SYSTEM_LIST
        {
            return None;
        }
        let mut hwnd = windows::Win32::Foundation::HWND::default();
        WindowFromAccessibleObject(&a, Some(&mut hwnd)).ok()?;
        (hwnd.0 as isize == expected).then_some(())
    }
}
fn near(a: POINT, b: POINT, drag: bool) -> bool {
    let (x, y) = if drag {
        (SM_CXDRAG, SM_CYDRAG)
    } else {
        (SM_CXDOUBLECLK, SM_CYDOUBLECLK)
    };
    unsafe {
        (a.x - b.x).abs() * 2 <= GetSystemMetrics(x) && (a.y - b.y).abs() * 2 <= GetSystemMetrics(y)
    }
}
#[derive(Clone, Copy)]
struct Down {
    p: POINT,
    hwnd: isize,
    time: u32,
}
pub struct Probe {
    pub p: POINT,
    id: u64,
    when: u64,
    before: isize,
    hwnd: isize,
    ok: bool,
}
pub struct Mouse {
    hwnd: HWND,
    down: Option<Down>,
    prev: Option<Down>,
    id: u64,
    checking: bool,
}
impl Mouse {
    pub fn new(hwnd: HWND) -> Option<Self> {
        if registered() != Some(None) || !register(hwnd, RIDEV_INPUTSINK) {
            return None;
        }
        Some(Self {
            hwnd,
            down: None,
            prev: None,
            id: 0,
            checking: false,
        })
    }
    pub fn observe(
        &mut self,
        packet: Packet,
        blocked: bool,
        publish: impl FnOnce(Probe) + Send + 'static,
    ) {
        let Packet { p, time, buttons } = packet;
        if self.down.is_some_and(|d| !near(d.p, p, true)) {
            self.down = None
        }
        if buttons == 0 {
            return;
        }
        self.id = self.id.wrapping_add(1);
        let swapped = unsafe { GetSystemMetrics(SM_SWAPBUTTON) } != 0;
        let button = if swapped { 4 } else { 1 };
        if blocked
            || [
                VK_SHIFT,
                VK_CONTROL,
                VK_MENU,
                VK_LWIN,
                VK_RWIN,
                VK_MBUTTON,
                VK_XBUTTON1,
                VK_XBUTTON2,
                if swapped { VK_LBUTTON } else { VK_RBUTTON },
            ]
            .into_iter()
            .any(key)
        {
            self.down = None;
            return;
        }
        if buttons == button {
            self.down = surface(p)
                .map(|(hwnd, _)| Down { p, hwnd, time })
                .filter(|d| {
                    !self.prev.is_some_and(|prev| {
                        d.hwnd == prev.hwnd
                            && time.wrapping_sub(prev.time) <= unsafe { GetDoubleClickTime() }
                            && near(p, prev.p, false)
                    })
                });
            return;
        }
        let Some(start) = self.down.take() else {
            return;
        };
        if buttons != button * 2 || self.checking || surface(p).map(|v| v.0) != Some(start.hwnd) {
            return;
        }
        self.prev = Some(start);
        self.checking = true;
        let mut probe = Probe {
            p,
            id: self.id,
            when: now(),
            before: unsafe { GetForegroundWindow() } as isize,
            hwnd: start.hwnd,
            ok: false,
        };
        std::thread::spawn(move || {
            let _com = Apartment::init(false);
            probe.ok = blank(start.p, start.hwnd).is_some()
                && ((p.x == start.p.x && p.y == start.p.y) || blank(p, start.hwnd).is_some());
            publish(probe)
        });
    }
    pub fn accept(&mut self, result: &Probe) -> bool {
        self.checking = false;
        if !result.ok
            || self.id != result.id
            || now().saturating_sub(result.when) >= 750
            || surface(result.p).map(|v| v.0) != Some(result.hwnd)
        {
            return false;
        }
        unsafe {
            let top = GetForegroundWindow();
            !top.is_null()
                && (top as isize == result.before
                    || top == GetAncestor(result.hwnd as HWND, GA_ROOT))
        }
    }
}
impl Drop for Mouse {
    fn drop(&mut self) {
        if registered() == Some(Some(self.hwnd)) {
            register(null_mut(), RIDEV_REMOVE);
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn partial_shortcut_releases_only_accepted_keys() {
        for (n, t) in [
            (0, vec![4]),
            (1, vec![4, 1]),
            (2, vec![4, 2]),
            (3, vec![4, 1]),
            (4, vec![4]),
        ] {
            let mut calls = Vec::new();
            let success = chord(VK_TAB, |s| {
                if !calls.is_empty() {
                    assert!(
                        s.iter()
                            .all(|k| unsafe { k.Anonymous.ki.dwFlags } == KEYEVENTF_KEYUP)
                    )
                }
                calls.push(s.len());
                n
            });
            assert_eq!((success, calls), (n == 4, t))
        }
    }
}
