//! Desktop and preview share the scene, command router and message thread.
use crate::{
    apps::{self, App, Order, Window},
    config::{self, Finish, Options, Tile},
    motion::{Corner, Point, Rect, RevealTrigger, rect},
    os::{
        self, audio,
        composite::{Backdrop, Composition},
        image::Image,
        light::{Light, Lighting},
        session::Request,
        *,
    },
    ui::{self, canvas::*, *},
};
use std::{
    cell::RefCell,
    collections::{HashMap, HashSet, VecDeque},
    path::{Path, PathBuf},
    ptr::{null, null_mut},
    sync::mpsc,
    thread,
};
use windows::core::{Error as WinError, Result as WinResult};
use windows_sys::Win32::{
    Foundation::*,
    Graphics::{Dwm::*, Gdi::*},
    UI::{HiDpi::*, Input::KeyboardAndMouse::*, WindowsAndMessaging::*},
};
const CLASS: &str = "Cove.Rust.Surface";
const NOTIFY: u32 = WM_APP + 30;
const BIN_CHANGED: u32 = WM_APP + 31;
const TRAY_CHANGED: u32 = WM_APP + 32;
mod surface;
use surface::*;
mod cards;
mod menu;
mod pump;
mod welcome;

mod services;
use menu::{Choice, List, Popup};
use pump::{Input, Msg};
use services::{Bus, Notice, Services};
mod actions;
mod pointer;
mod runtime;

struct Press {
    view: usize,
    action: Action,
    pos: POINT,
    identity: Identity,
    double: bool,
    dragging: bool,
    target: Option<Action>,
    since: u64,
}
#[derive(PartialEq, Default)]
enum Identity {
    #[default]
    None,
    App(String, Option<apps::Link>),
    Tray(String),
    Track(u64),
}
impl Identity {
    fn new(a: Action, s: &Shared) -> Self {
        match a {
            Action::App(i) => s
                .apps
                .get(i)
                .map(|a| Self::App(a.key.clone(), a.pin.clone()))
                .unwrap_or_default(),
            Action::Tray(i) | Action::Pin(i) => s
                .tray
                .get(i)
                .map(|v| Self::Tray(v.key.clone()))
                .unwrap_or_default(),
            Action::Transport(_) => s
                .track
                .as_ref()
                .map(|v| Self::Track(v.revision))
                .unwrap_or_default(),
            _ => Self::None,
        }
    }
}
struct Retry {
    view: usize,
    key: String,
    point: POINT,
    when: u64,
}
const NEVER: u64 = u64::MAX;
struct Due {
    visibility: u64,
    windows: u64,
    desktop: u64,
    edges: u64,
    wall: u64,
    quick: u64,
    update: u64,
    tray: u64,
    check: u64,
    pointer: u64,
    frame: u64,
    taskbar: u64,
    bin: u64,
}
impl Default for Due {
    fn default() -> Self {
        Self {
            visibility: 0,
            windows: NEVER,
            desktop: NEVER,
            edges: NEVER,
            wall: NEVER,
            quick: NEVER,
            update: NEVER,
            tray: NEVER,
            check: 0,
            pointer: 0,
            frame: 0,
            taskbar: NEVER,
            bin: NEVER,
        }
    }
}
impl Due {
    fn nearest(&self) -> u64 {
        [
            self.visibility,
            self.windows,
            self.desktop,
            self.edges,
            self.wall,
            self.quick,
            self.update,
            self.tray,
            self.check,
            self.pointer,
            self.frame,
            self.taskbar,
            self.bin,
        ]
        .into_iter()
        .min()
        .unwrap()
    }
}
struct Cove {
    views: Vec<View>,
    cards: Option<cards::Cards>,
    tip: Option<Surface>,
    menu: Option<Popup>,
    mouse: Option<gestures::Mouse>,
    hooks: Option<events::Hooks>,
    _bin: Option<image::BinNotifications>,
    tray: Option<tray::Tray>,
    indicator: Option<tray::Indicator>,
    lease: taskbar::Lease,
    comp: Option<Composition>,
    effects: bool,
    owner: Native,
    services: Option<Services>,
    bus: Bus,
    rx: mpsc::Receiver<Notice>,
    dir: PathBuf,
    pending_wallpaper: Option<PathBuf>,
    trial: bool,
    smoke: bool,
    created: u32,
    s: Shared,
    raw: Vec<App>,
    order: Order,
    outputs: Vec<audio::Device>,
    bluetooth: Vec<String>,
    games: HashSet<String>,
    alerts: HashMap<isize, u32>,
    due: Due,
    stamp: u64,
    serial: u64,
    quick_id: u64,
    outputs_pending: bool,
    output_again: bool,
    frame_time: std::time::Instant,
    frames: u64,
    press: Option<Press>,
    pos: POINT,
    last_buttons: bool,
    ignore_click_until: u64,
    retry: Option<Retry>,
    running: bool,
    exit_code: i32,
    allow_lease: bool,
}
impl Drop for Cove {
    fn drop(&mut self) {
        self.mouse = None;
        self.menu = None;
        self.cards = None;
        self.tip = None;
        self.hooks = None;
        self.tray = None;
        self.indicator = None;
        self.views.clear();
        self.lease.release();
        self.services = None;
    }
}
impl Cove {
    fn next(&mut self) -> u64 {
        self.serial += 1;
        self.serial
    }
    fn mark(&mut self, flags: u8) {
        for v in &mut self.views {
            v.dirty |= flags
        }
    }
    fn target(&self, p: POINT) -> usize {
        self.views
            .iter()
            .position(|v| !v.scene.blocked && v.area.contains(p))
            .or_else(|| self.views.iter().position(|v| !v.scene.blocked))
            .unwrap_or(0)
    }
    fn save(&self) {
        if !self.trial && self.s.options.save(&self.dir).is_err() {
            self.warn("无法保存设置。本次修改只会保留到退出。")
        }
    }
    fn warn(&self, text: &str) {
        if !self.smoke {
            message(self.owner.0, text)
        }
    }
    fn empty(&self) -> bool {
        self.menu.is_none()
            && self.cards.is_none()
            && self.press.is_none()
            && self
                .views
                .iter()
                .all(|v| v.scene.pane == Pane::None && v.file_target.is_none())
    }
    fn reveal(&mut self, i: usize, pane: Pane, toggle: bool) {
        if i >= self.views.len() || self.views[i].scene.blocked {
            return;
        }
        self.dismiss();
        self.cancel();
        let v = &mut self.views[i];
        if v.normal() && !self.smoke && unsafe { IsIconic(v.main()) } != 0 {
            unsafe {
                ShowWindow(v.main(), SW_RESTORE);
            }
        }
        v.scene.show(pane, &self.s, toggle);
        v.dirty = ALL;
        v.top = true;
        v.focus_panel = v.scene.reveal.goal == 1. && !self.smoke;
        if v.scene.reveal.goal == 1. && pane == Pane::Controls {
            self.quick(i, true);
        }
    }
    fn close(&mut self, i: usize) {
        if let Some(v) = self.views.get_mut(i)
            && v.scene.reveal.goal > 0.
        {
            v.scene.show(Pane::None, &self.s, false);
            v.dirty = ALL;
        }
    }
    fn close_cards(&mut self) {
        if let Some(cards) = self.cards.take()
            && let Some(v) = self.views.get_mut(cards.view)
        {
            v.scene.preview = None;
            v.hover_since = now();
            v.dirty |= BODY
        }
    }
    fn dismiss(&mut self) {
        self.menu = None;
        self.tip = None;
        self.retry = None;
        self.close_cards();
    }
    fn close_all(&mut self) {
        self.dismiss();
        for i in 0..self.views.len() {
            self.close(i)
        }
    }
    fn cancel(&mut self) {
        if let Some(press) = self.press.take()
            && let Some(v) = self.views.get_mut(press.view)
        {
            v.scene.drag = None;
            v.scene.target = None;
            v.scene.merging = false;
            v.dirty |= BODY;
        }
        unsafe {
            if !GetCapture().is_null() {
                ReleaseCapture();
            }
        }
    }
    fn notice_feed(&self, flags: u8) {
        if let Some(work) = &self.services {
            work.feed.refresh(flags)
        }
    }
    fn refresh_status(&self, all: bool) {
        if let Some(work) = &self.services {
            work.devices.refresh(all)
        }
    }
}

mod diagnostics;
pub use diagnostics::{measure, probe, render, smoke};

pub fn startup_log(stage: &str) {
    use std::io::Write;
    let dir = config::home();
    if std::fs::create_dir_all(&dir).is_err() {
        return;
    }
    let path = dir.join("startup.log");
    let append = path.metadata().is_ok_and(|m| m.len() < 16384);
    if let Ok(mut f) = std::fs::OpenOptions::new()
        .create(true)
        .write(true)
        .append(append)
        .truncate(!append)
        .open(path)
    {
        let t = Date::now();
        let _ = writeln!(
            f,
            "{:04}-{:02}-{:02} {:02}:{:02}   {stage}",
            t.year, t.month, t.day, t.hour, t.minute
        );
    }
}
type ResultBox<T> = std::result::Result<T, Box<dyn std::error::Error>>;
pub fn launch(mode: &str) -> ResultBox<i32> {
    let dir = config::home();
    let trial = mode == "--trial";
    let instance = if trial {
        None
    } else {
        let Some(instance) = session::Instance::acquire()? else {
            return Ok(session::notify(mode));
        };
        if mode == "--quit" {
            return Ok(i32::from(!taskbar::released(&dir)));
        }
        if mode == "--restore-taskbar" {
            return Ok(taskbar::restore_preference(&dir, taskbar::recover(&dir)));
        }
        Some(instance)
    };
    if mode == "--startup" {
        startup_log("正在等待资源管理器");
        for _ in 0..60 {
            if !taskbar::explorer_tray().is_null() {
                break;
            }
            thread::sleep(std::time::Duration::from_millis(250));
        }
    }
    let recovered = trial || taskbar::recover(&dir);
    pump::register()?;
    let mut options = Options::load(&dir);
    if mode.is_empty() && !dir.join("desktop.json").exists() {
        let Some(desktop) = welcome::ask()? else {
            return Ok(0);
        };
        options.desktop = desktop;
        if options.save(&dir).is_err() {
            message(
                null_mut(),
                "无法保存偏好。本次仍可试用，下次启动将再次显示引导。",
            )
        }
    }
    options.start_on_login = !trial && shell::startup(true);
    if mode == "--desktop" {
        options.desktop = true
    }
    if mode == "--preview" || trial {
        options.desktop = false
    }
    if trial {
        options.hide_taskbar = false;
        options.auto_check_updates = false
    }
    let mut s = Shared::new(options);
    s.tiles = Tile::load(&dir);
    let handles = instance.as_ref().map(|v| v.handles()).unwrap_or_default();
    let mut app = Cove::new(s, dir, trial, false, recovered)?;
    if !recovered {
        app.warn("未能确认上次的任务栏状态已恢复，本次不接管系统任务栏。")
    }
    match mode {
        "--controls" => app.request(Request::Controls),
        "--tray" => app.request(Request::Tray),
        "--startup" => startup_log("窗口已就绪"),
        _ => (),
    }
    Ok(app.run(&handles)?)
}
pub(crate) use menu::render_header_menu;
