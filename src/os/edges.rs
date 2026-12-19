//! Keep Explorer's work area stable when the Dock contents change. Negotiate
//! from monitor bounds, including monitors with a negative origin.
use super::*;
use crate::config::Options;
use windows::core::Result;
use windows_sys::Win32::UI::Shell::*;

pub const APPBAR_MSG: u32 = WM_APP + 14;
const FLAGS: u32 = SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOMOVE | SWP_NOSIZE;
pub static ROUTING: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
struct Route(HWND);
impl Route {
    fn begin() -> Option<Self> {
        unsafe {
            let class = wide("Shell_TrayWnd");
            let first = FindWindowExW(null_mut(), null_mut(), class.as_ptr(), null());
            if first.is_null() {
                return None;
            }
            if pid(first) != std::process::id() {
                return Some(Self(null_mut()));
            }
            ROUTING.store(true, std::sync::atomic::Ordering::Release);
            let guard = Self(first);
            if SetWindowPos(first, HWND_BOTTOM, 0, 0, 0, 0, FLAGS) == 0
                || FindWindowExW(null_mut(), null_mut(), class.as_ptr(), null())
                    != taskbar::explorer_tray()
            {
                return None;
            }
            Some(guard)
        }
    }
}
impl Drop for Route {
    fn drop(&mut self) {
        if !self.0.is_null() {
            if pid(self.0) == std::process::id() {
                unsafe {
                    SetWindowPos(self.0, HWND_TOPMOST, 0, 0, 0, 0, FLAGS);
                }
            }
            ROUTING.store(false, std::sync::atomic::Ordering::Release);
        }
    }
}
struct Edge {
    window: Native,
    display: Bounds,
    edge: u32,
    explorer: HWND,
    last: Option<Bounds>,
    bounds: Option<Bounds>,
}
impl Edge {
    fn new(class: &str, display: Bounds, edge: u32) -> Result<Self> {
        let window = Native::create(
            class,
            "Cove AppBar",
            WS_POPUP,
            WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT,
            Bounds::new(
                display.left,
                if edge == ABE_TOP {
                    display.top
                } else {
                    display.bottom - 1
                },
                display.w(),
                1,
            ),
            null_mut(),
        )?;
        Ok(Self {
            window,
            display,
            edge,
            explorer: null_mut(),
            last: None,
            bounds: None,
        })
    }
    fn data(&self) -> APPBARDATA {
        APPBARDATA {
            cbSize: size_of::<APPBARDATA>() as u32,
            hWnd: self.window.0,
            uCallbackMessage: APPBAR_MSG,
            uEdge: self.edge,
            rc: self.display.into(),
            lParam: 0,
        }
    }
    fn release(&mut self) {
        if !self.explorer.is_null() {
            unsafe {
                SHAppBarMessage(ABM_REMOVE, &mut self.data());
            }
        }
        self.explorer = null_mut();
        self.last = None;
        self.bounds = None;
    }
    fn valid(&self, r: Bounds) -> bool {
        let d = self.display;
        r.w() > 0
            && r.h() > 0
            && r.left >= d.left
            && r.right <= d.right
            && r.top >= d.top
            && r.bottom <= d.bottom
    }
    fn configure(&mut self, height: i32, force: bool) -> bool {
        let shell = taskbar::explorer_tray();
        if self.explorer != shell || height == 0 {
            self.release()
        }
        if height == 0 {
            return true;
        }
        if shell.is_null() {
            return false;
        }
        unsafe {
            if self.explorer.is_null() {
                if SHAppBarMessage(ABM_NEW, &mut self.data()) == 0 {
                    return false;
                }
                self.explorer = shell;
            }
            let mut request = self.data();
            if SHAppBarMessage(ABM_QUERYPOS, &mut request) == 0
                || !self.valid(request.rc.into())
                || request.rc.bottom - request.rc.top < height
            {
                self.release();
                return false;
            }
            if self.edge == ABE_TOP {
                request.rc.bottom = request.rc.top + height
            } else {
                request.rc.top = request.rc.bottom - height
            }
            let proposal = Bounds::from(request.rc);
            if !force && self.last == Some(proposal) {
                return true;
            }
            if SHAppBarMessage(ABM_SETPOS, &mut request) == 0 || !self.valid(request.rc.into()) {
                self.release();
                return false;
            }
            let b = Bounds::from(request.rc);
            if MoveWindow(self.window.0, b.left, b.top, b.w(), b.h(), 0) == 0 {
                self.release();
                return false;
            }
            SHAppBarMessage(ABM_WINDOWPOSCHANGED, &mut request);
            self.last = Some(proposal);
            self.bounds = Some(b);
            true
        }
    }
}
impl Drop for Edge {
    fn drop(&mut self) {
        if !self.explorer.is_null() {
            let _route = Route::begin();
            self.release()
        }
    }
}
pub struct Edges {
    top: Edge,
    bottom: Edge,
}
fn shared_bottom(d: Bounds, work: Bounds, bottom: Option<Bounds>, strip: i32) -> i32 {
    if strip > 0 && work.bottom + bottom.map_or(0, Bounds::h) == d.bottom - strip {
        strip
    } else {
        0
    }
}
fn include(work: Bounds, top: Option<Bounds>, bottom: Option<Bounds>) -> Bounds {
    Bounds {
        top: top.map_or(work.top, |t| t.top),
        bottom: bottom.map_or(work.bottom, |b| b.bottom),
        ..work
    }
}
impl Edges {
    pub fn new(class: &str, d: Bounds) -> Result<Self> {
        Ok(Self {
            top: Edge::new(class, d, ABE_TOP)?,
            bottom: Edge::new(class, d, ABE_BOTTOM)?,
        })
    }
    pub fn update(
        &mut self,
        s: &Screen,
        options: &Options,
        hidden: bool,
        force: bool,
    ) -> (Bounds, bool) {
        let d = s.bounds;
        let k = crate::ui::Scene::fit(d.w(), d.h(), s.scale);
        let strip = if options.hide_taskbar {
            taskbar::bottom_height(d, options.all_screens, hidden)
        } else {
            0
        };
        let work = || Screen::read(s.monitor as HMONITOR).map_or(s.work, |m| m.work);
        let reserved = if options.dock_auto_hide {
            0
        } else {
            (options.dock_reserve() * k).ceil() as i32
        };
        let shared = shared_bottom(d, work(), self.bottom.bounds, strip);
        let height = if options.menu_bar {
            (35. * k).ceil() as i32
        } else {
            0
        };
        let mut success = false;
        if let Some(_route) = Route::begin() {
            let ok = self.top.configure(height, force);
            success = self.bottom.configure((reserved - shared).max(0), force) && ok;
        }
        let mut area = include(work(), self.top.bounds, self.bottom.bounds);
        if hidden && area.bottom == d.bottom - strip {
            area.bottom = d.bottom
        }
        (area, success)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn never_double_subtract_reserved_space() {
        let screen = Bounds::new(-2560, 0, 2560, 1440);
        let top = Bounds::new(-2560, 0, 2560, 44);
        let bottom = Bounds::new(-2560, 1332, 2560, 48);
        let work = Bounds::new(-2560, 44, 2560, 1288);
        assert_eq!(shared_bottom(screen, work, Some(bottom), 60), 60);
        assert_eq!(
            include(work, Some(top), Some(bottom)),
            Bounds::new(-2560, 0, 2560, 1380)
        );
        assert_eq!(shared_bottom(screen, work, None, 60), 0);
    }
}
