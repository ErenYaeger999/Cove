//! WndProc never borrows the application state. Direct2D, OLE, native menus
//! and shell calls may all enter nested message loops on this thread.
use super::*;
pub struct Msg {
    pub h: HWND,
    pub msg: u32,
    pub w: usize,
    pub l: isize,
    pub p: POINT,
    pub shift: bool,
    pub ctrl: bool,
    pub alt: bool,
}
pub enum Input {
    Window(Msg),
    Raw(gestures::Packet),
    Session(Request),
    Drop(isize, files::DropEvent),
    Quit,
}
thread_local! {static INPUT:RefCell<VecDeque<Input>>=const{RefCell::new(VecDeque::new())};}
pub fn push(event: Input) {
    INPUT.with(|q| q.borrow_mut().push_back(event))
}
pub fn pop() -> Option<Input> {
    INPUT.with(|q| q.borrow_mut().pop_front())
}
pub fn clear() {
    INPUT.with(|q| q.borrow_mut().clear());
}
pub unsafe extern "system" fn proc(h: HWND, msg: u32, w: usize, l: isize) -> isize {
    if let Some(result) = shell::menu_message(h, msg, w, l) {
        return result;
    }
    unsafe {
        match msg {
            WM_INPUT => {
                if let Some(raw) = gestures::packet(l) {
                    push(Input::Raw(raw))
                }
                return DefWindowProcW(h, msg, w, l);
            }
            WM_MOUSEACTIVATE if GetWindowLongW(h, GWL_EXSTYLE) as u32 & WS_EX_NOACTIVATE != 0 => {
                return MA_NOACTIVATE as isize;
            }
            WM_ERASEBKGND => return 1,
            WM_PAINT => {
                ValidateRect(h, null());
            }
            WM_QUERYENDSESSION => return 1,
            WM_ENDSESSION if w != 0 => {
                push(Input::Quit);
                return 0;
            }
            WM_DPICHANGED
                if l != 0 && GetWindowLongW(h, GWL_STYLE) as u32 & WS_CAPTION == WS_CAPTION =>
            {
                let r = *(l as *const RECT);
                SetWindowPos(
                    h,
                    null_mut(),
                    r.left,
                    r.top,
                    r.right - r.left,
                    r.bottom - r.top,
                    SWP_NOACTIVATE | SWP_NOZORDER,
                );
            }
            WM_CLOSE
            | WM_CANCELMODE
            | WM_CAPTURECHANGED
            | WM_COMMAND
            | WM_ACTIVATEAPP
            | WM_SETFOCUS
            | WM_KILLFOCUS
            | WM_SIZE
            | WM_MOVE
            | WM_DISPLAYCHANGE
            | WM_SETTINGCHANGE
            | WM_DWMCOMPOSITIONCHANGED
            | WM_THEMECHANGED
            | WM_TIMECHANGE
            | WM_POWERBROADCAST
            | WM_DEVICECHANGE
            | WM_INPUTLANGCHANGE
            | WM_MOUSEMOVE
            | WM_MOUSEWHEEL
            | WM_LBUTTONDOWN
            | WM_LBUTTONUP
            | WM_LBUTTONDBLCLK
            | WM_RBUTTONDOWN
            | WM_RBUTTONUP
            | WM_MBUTTONUP
            | WM_KEYDOWN
            | WM_CONTEXTMENU => (),
            NOTIFY => return 0,
            _ if msg >= WM_APP => (),
            _ => return DefWindowProcW(h, msg, w, l),
        }
        let mouse = matches!(
            msg,
            WM_MOUSEMOVE
                | WM_MOUSEWHEEL
                | WM_LBUTTONDOWN
                | WM_LBUTTONUP
                | WM_LBUTTONDBLCLK
                | WM_RBUTTONDOWN
                | WM_RBUTTONUP
                | WM_MBUTTONUP
                | WM_CONTEXTMENU
        );
        let mut p = POINT::default();
        if mouse {
            p.x = l as i16 as i32;
            p.y = (l >> 16) as i16 as i32;
            if msg != WM_MOUSEWHEEL && msg != WM_CONTEXTMENU {
                ClientToScreen(h, &mut p);
            }
        }
        let mods = mouse || msg == WM_KEYDOWN;
        let m = Msg {
            h,
            msg,
            w,
            l,
            p,
            shift: mods && GetKeyState(VK_SHIFT as i32) < 0,
            ctrl: mods && GetKeyState(VK_CONTROL as i32) < 0,
            alt: mods && GetKeyState(VK_MENU as i32) < 0,
        };
        INPUT.with(|q| {
            let mut q = q.borrow_mut();
            if matches!(msg, WM_MOUSEMOVE | WM_PAINT | WM_SIZE | WM_MOVE)
                && matches!(q.back(),Some(Input::Window(prev)) if prev.msg==msg&&prev.h==h)
            {
                q.pop_back();
            }
            q.push_back(Input::Window(m))
        });
        if matches!(msg, WM_POWERBROADCAST | WM_DEVICECHANGE) {
            return 1;
        }
        if matches!(
            msg,
            WM_ACTIVATEAPP
                | WM_KILLFOCUS
                | WM_SETFOCUS
                | WM_INPUTLANGCHANGE
                | WM_SETTINGCHANGE
                | WM_THEMECHANGED
        ) {
            return DefWindowProcW(h, msg, w, l);
        }
    }
    0
}
use windows_sys::Win32::System::Threading::*;
thread_local! {
    static TIMER:Option<Handle>=Handle::new(unsafe{CreateWaitableTimerExW(null(),null(),CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,TIMER_ALL_ACCESS)});
    static IDLE:std::cell::Cell<Option<bool>>=const{std::cell::Cell::new(None)};
    static ECO:std::cell::Cell<bool>=const{std::cell::Cell::new(false)};
}
pub fn idle(value: bool) -> bool {
    IDLE.with(|c| {
        if c.replace(Some(value)) != Some(value) {
            let mask = if value {
                THREAD_POWER_THROTTLING_EXECUTION_SPEED
            } else {
                0
            };
            let flags = THREAD_POWER_THROTTLING_STATE {
                Version: THREAD_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask: mask,
                StateMask: mask,
            };
            let ok = unsafe {
                SetThreadInformation(
                    GetCurrentThread(),
                    ThreadPowerThrottling,
                    (&raw const flags).cast(),
                    size_of_val(&flags) as u32,
                )
            } != 0;
            if value {
                ECO.with(|v| v.set(ok))
            }
        }
    });
    ECO.with(|v| v.get())
}
pub fn wait(events: &[HANDLE], ms: u32) -> WinResult<()> {
    wait_precise(events, ms as f64)
}
pub fn wait_precise(events: &[HANDLE], ms: f64) -> WinResult<()> {
    unsafe {
        let ms = if INPUT.with(|q| q.borrow().is_empty()) {
            ms
        } else {
            0.
        };
        let mut handles = [null_mut(); 5];
        let mut count = events.len();
        handles[..count].copy_from_slice(events);
        let mut timeout = ms.ceil() as u32;
        // Arm a one-shot timer only while animating. All four session signals
        // and queued window messages can interrupt it immediately.
        if ms > 0.
            && ms < 34.
            && let Some(timer) = TIMER.with(|t| t.as_ref().map(|t| t.0))
        {
            let due = -((ms * 10000.).round() as i64).max(1);
            if SetWaitableTimer(timer, &due, 0, None, null(), 0) != 0 {
                handles[count] = timer;
                count += 1;
                timeout = 100;
            }
        }
        let n = MsgWaitForMultipleObjectsEx(
            count as u32,
            if count == 0 { null() } else { handles.as_ptr() },
            timeout,
            QS_ALLINPUT,
            MWMO_INPUTAVAILABLE,
        );
        if n == WAIT_FAILED {
            return Err(WinError::from_thread());
        }
        if n < events.len() as u32 {
            push(Input::Session(session::Instance::signal(n as usize)))
        }
        let mut msg = MSG::default();
        for _ in 0..256 {
            if PeekMessageW(&mut msg, null_mut(), 0, 0, PM_REMOVE) == 0 {
                break;
            }
            if msg.message == WM_QUIT {
                push(Input::Quit);
                break;
            }
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }
    Ok(())
}
pub fn icon() -> HICON {
    unsafe {
        let h = LoadIconW(
            windows_sys::Win32::System::LibraryLoader::GetModuleHandleW(null()),
            // MAKEINTRESOURCEW(1) refers to the icon in Cove.rc.
            std::ptr::without_provenance::<u16>(1),
        );
        if !h.is_null() {
            h
        } else {
            LoadIconW(null_mut(), IDI_APPLICATION)
        }
    }
}
pub fn register() -> WinResult<()> {
    Native::register(CLASS, Some(proc), icon())
}
