//! OLE file drops. Expose only a copy effect, never move or delete originals.
use super::*;
use crate::apps::App;
use std::{
    cell::{Cell, RefCell},
    os::windows::ffi::OsStringExt,
    rc::Rc,
};
use windows::{
    Win32::{
        Foundation::{HWND as Window, POINTL},
        System::{Com::*, Ole::*, SystemServices::MODIFIERKEYS_FLAGS},
    },
    core::{Ref, Result, implement},
};
use windows_sys::Win32::UI::Shell::{DragQueryFileW, HDROP};

pub struct Ole;
impl Ole {
    pub fn new() -> Result<Self> {
        unsafe { OleInitialize(None)? }
        Ok(Self)
    }
}
impl Drop for Ole {
    fn drop(&mut self) {
        unsafe { OleUninitialize() }
    }
}

fn format() -> FORMATETC {
    FORMATETC {
        cfFormat: CF_HDROP.0,
        ptd: null_mut(),
        dwAspect: DVASPECT_CONTENT.0,
        lindex: -1,
        tymed: TYMED_HGLOBAL.0 as u32,
    }
}
struct Medium(STGMEDIUM);
impl Drop for Medium {
    fn drop(&mut self) {
        unsafe { ReleaseStgMedium(&mut self.0) }
    }
}
fn paths(data: &IDataObject) -> Option<Vec<PathBuf>> {
    unsafe {
        let m = Medium(data.GetData(&format()).ok()?);
        if m.0.tymed != TYMED_HGLOBAL.0 as u32 {
            return None;
        }
        let handle = m.0.u.hGlobal.0 as HDROP;
        let count = DragQueryFileW(handle, u32::MAX, null_mut(), 0);
        if !(1..=1024).contains(&count) {
            return None;
        }
        let mut files = Vec::new();
        let mut total = 0;
        for i in 0..count {
            let n = DragQueryFileW(handle, i, null_mut(), 0);
            if !(1..32768).contains(&n) {
                return None;
            }
            total += n;
            if total > 1024 * 1024 {
                return None;
            }
            let mut path = vec![0; n as usize + 1];
            if DragQueryFileW(handle, i, path.as_mut_ptr(), n + 1) != n {
                return None;
            }
            let path = PathBuf::from(std::ffi::OsString::from_wide(&path[..n as usize]));
            if !path.is_absolute() {
                return None;
            }
            files.push(path);
        }
        Some(files)
    }
}
pub struct Zone {
    pub bounds: Bounds,
    pub app: App,
}
pub enum DropEvent {
    Over(Option<String>),
    Failed,
}
struct State {
    hwnd: HWND,
    zones: RefCell<Vec<Zone>>,
    notify: Box<dyn Fn(DropEvent)>,
    hover: RefCell<Option<App>>,
    files: Cell<bool>,
}
impl State {
    fn hit(&self, p: &POINTL) -> Option<App> {
        self.zones
            .borrow()
            .iter()
            .find(|z| z.bounds.contains(POINT { x: p.x, y: p.y }))
            .map(|z| z.app.clone())
    }
    fn track(&self, app: Option<App>) {
        let same = self.hover.borrow().as_ref().map(|a| (&a.key, &a.pin))
            == app.as_ref().map(|a| (&a.key, &a.pin));
        if same {
            return;
        }
        (self.notify)(DropEvent::Over(app.as_ref().map(|a| a.key.clone())));
        self.hover.replace(app);
    }
    fn over(&self, p: &POINTL, effect: *mut DROPEFFECT) {
        if effect.is_null() {
            return;
        }
        let app = if self.files.get() && unsafe { *effect }.contains(DROPEFFECT_COPY) {
            self.hit(p)
        } else {
            None
        };
        unsafe {
            *effect = if app.is_some() {
                DROPEFFECT_COPY
            } else {
                DROPEFFECT_NONE
            }
        }
        self.track(app);
    }
}
#[implement(IDropTarget)]
struct Target(Rc<State>);
impl IDropTarget_Impl for Target_Impl {
    fn DragEnter(
        &self,
        data: Ref<IDataObject>,
        _: MODIFIERKEYS_FLAGS,
        p: &POINTL,
        effect: *mut DROPEFFECT,
    ) -> Result<()> {
        self.0.files.set(
            data.as_ref()
                .is_some_and(|d| unsafe { d.QueryGetData(&format()).is_ok() }),
        );
        self.0.over(p, effect);
        Ok(())
    }
    fn DragOver(&self, _: MODIFIERKEYS_FLAGS, p: &POINTL, effect: *mut DROPEFFECT) -> Result<()> {
        self.0.over(p, effect);
        Ok(())
    }
    fn DragLeave(&self) -> Result<()> {
        self.0.files.set(false);
        self.0.track(None);
        Ok(())
    }
    fn Drop(
        &self,
        data: Ref<IDataObject>,
        _: MODIFIERKEYS_FLAGS,
        p: &POINTL,
        effect: *mut DROPEFFECT,
    ) -> Result<()> {
        let copy = !effect.is_null() && unsafe { *effect }.contains(DROPEFFECT_COPY);
        if copy && self.0.files.get() {
            unsafe { *effect = DROPEFFECT_NONE }
            let expected = self.0.hover.borrow().clone();
            if let Some(app) = expected
                && let Some(files) = data.as_ref().and_then(paths)
                && self
                    .0
                    .hit(p)
                    .is_some_and(|a| a.key == app.key && a.pin == app.pin)
                && shell::start(&app, &files, self.0.hwnd)
            {
                unsafe { *effect = DROPEFFECT_COPY }
            } else {
                (self.0.notify)(DropEvent::Failed)
            }
        } else if !effect.is_null() {
            unsafe { *effect = DROPEFFECT_NONE }
        }
        self.DragLeave()
    }
}
pub struct Registration(Rc<State>);
impl Registration {
    pub fn new(hwnd: HWND, notify: impl Fn(DropEvent) + 'static) -> Result<Self> {
        let state = Rc::new(State {
            hwnd,
            zones: Default::default(),
            notify: Box::new(notify),
            hover: Default::default(),
            files: Default::default(),
        });
        let target: IDropTarget = Target(state.clone()).into();
        unsafe { RegisterDragDrop(Window(hwnd), &target)? }
        Ok(Self(state))
    }
    pub fn update(&self, zones: Vec<Zone>) {
        self.0.zones.replace(zones);
    }
}
impl Drop for Registration {
    fn drop(&mut self) {
        unsafe {
            let _ = RevokeDragDrop(Window(self.0.hwnd));
        }
    }
}
