pub mod canvas;
pub mod glass;

pub(crate) mod bars;
mod panels;
use crate::{
    apps::App,
    config::{Finish, Options, Tile},
    motion::{Dock, Fade, Point, Rect, rect},
    os::{
        image::{self, Image},
        media::{Track, Transport},
    },
};
use canvas::*;
use glass::Glass;
use std::collections::HashMap;

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Status {
    pub input: String,
    pub battery: Option<u8>,
    pub charging: bool,
    pub volume: Option<u8>,
    pub muted: bool,
    pub wireless: bool,
    pub connected: bool,
    pub output: String,
    pub bluetooth: Option<bool>,
    pub device: String,
}
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub enum Release {
    #[default]
    Idle,
    Checking,
    Current,
    Available(String),
    Failed,
}
pub struct TrayItem {
    pub key: String,
    pub label: String,
    pub tooltip: String,
    pub icon: Image,
    pub pinned: bool,
}
#[derive(Clone, Copy, Default, PartialEq, Eq)]
pub struct Date {
    pub year: u16,
    pub month: u16,
    pub day: u16,
    pub weekday: u16,
    pub hour: u16,
    pub minute: u16,
}
impl Date {
    pub fn now() -> Self {
        let mut t = windows_sys::Win32::Foundation::SYSTEMTIME::default();
        unsafe { windows_sys::Win32::System::SystemInformation::GetLocalTime(&mut t) }
        Self {
            year: t.wYear,
            month: t.wMonth,
            day: t.wDay,
            weekday: t.wDayOfWeek,
            hour: t.wHour,
            minute: t.wMinute,
        }
    }
    fn days(self) -> usize {
        match self.month {
            2 if self.year.is_multiple_of(4)
                && (!self.year.is_multiple_of(100) || self.year.is_multiple_of(400)) =>
            {
                29
            }
            2 => 28,
            4 | 6 | 9 | 11 => 30,
            _ => 31,
        }
    }
    pub fn clock(self) -> String {
        format!(
            "{}月{}日  周{}   {:02}:{:02}",
            self.month,
            self.day,
            ["日", "一", "二", "三", "四", "五", "六"][self.weekday as usize % 7],
            self.hour,
            self.minute
        )
    }
}
pub struct Shared {
    pub options: Options,
    pub apps: Vec<App>,
    pub icons: HashMap<String, Image>,
    pub bin_full: bool,
    pub bins: [Option<Image>; 2],
    pub track: Option<Track>,
    pub status: Status,
    pub tiles: [Tile; 4],
    pub tray_enabled: bool,
    pub tray: Vec<TrayItem>,
    pub date: Date,
    pub release: Release,
    pub checked: String,
}
impl Shared {
    pub fn new(options: Options) -> Self {
        Self {
            options,
            apps: Vec::new(),
            icons: HashMap::new(),
            bin_full: false,
            bins: [image::recycle_icon(false), image::recycle_icon(true)],
            track: None,
            status: Status::default(),
            tiles: Tile::DEFAULT,
            tray_enabled: false,
            tray: Vec::new(),
            date: Date::now(),
            release: Release::Idle,
            checked: String::new(),
        }
    }
    pub fn has_update(&self) -> bool {
        matches!(self.release, Release::Available(_))
    }
    pub fn capsule(&self) -> Option<&Track> {
        self.track.as_ref().filter(|t| t.in_header)
    }
}
#[derive(Clone, Copy, Debug, Default, Eq, PartialEq)]
pub enum Pane {
    #[default]
    None,
    Appearance,
    Desktop,
    Wallpaper,
    Gestures,
    Updates,
    Controls,
    Calendar,
    More,
    Tray,
    About,
}
impl Pane {
    pub fn settings(self) -> bool {
        matches!(
            self,
            Self::Appearance | Self::Desktop | Self::Wallpaper | Self::Gestures | Self::Updates
        )
    }
    pub fn top(self) -> bool {
        matches!(self, Self::Controls | Self::Calendar | Self::Tray)
    }
    fn height(self, items: usize) -> f32 {
        match self {
            Self::Controls => 444.,
            Self::Calendar => 350.,
            Self::More => 326.,
            Self::Tray => 106. + 70. * items.div_ceil(4).clamp(1, 4) as f32,
            Self::About => 310.,
            _ => 402.,
        }
    }
}
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Switch {
    Zoom,
    Animate,
    MenuBar,
    Desktop,
    AutoHide,
    AllScreens,
    Startup,
    HideTaskbar,
    ShowDesktop,
    HotCorner,
    AutoCheck,
}
#[derive(Clone, Copy, Debug, Default, Eq, PartialEq)]
pub enum Action {
    #[default]
    None,
    Close,
    Menu,
    Settings,
    StartMenu,
    Bin,
    DockSpace,
    Pane(Pane),
    Tab(Pane),
    App(usize),
    Status(Tile),
    Media,
    Transport(Transport),
    Tray(usize),
    Pin(usize),
    Page(i8),
    Finish(i32),
    Size(i32),
    Toggle(Switch),
    Choose,
    Follow,
    Background,
    Exit,
    Check,
    Release,
    Tile(Tile),
    Edit,
    Output,
    Mixer,
    Volume(i8),
    Brightness(i8),
    Mute,
    VolumeSlider,
    BrightnessSlider,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Layer {
    Header,
    Dock,
    Panel,
    Preview,
}
pub struct Scene {
    pub dock: Dock,
    pub scale: f32,
    pub wall: Image,
    pub fallback: bool,
    pub brightness: Option<u8>,
    pub pane: Pane,
    pub reveal: Fade,
    pub last_settings: Pane,
    pub page: usize,
    pub pointer: Point,
    pub hover: Action,
    pub focused: Action,
    pub selected: Action,
    pub drag: Option<usize>,
    pub target: Option<usize>,
    pub merging: bool,
    pub preview: Option<usize>,
    pub blocked: bool,
    pub pass_header: bool,
    pub header_hits: Vec<(Rect, Action)>,
    pub panel_hits: Vec<(Rect, Action)>,
    pub glass: Glass,
    pub light_left: bool,
    pub light_right: bool,
}
impl Scene {
    pub fn new(w: i32, h: i32, dpi: f32, wall: Image, shared: &Shared) -> Self {
        let scale = Self::fit(w, h, dpi);
        let dock = Dock::new(
            w as f32 / scale,
            h as f32 / scale,
            shared.apps.len(),
            &shared.options,
        );
        let mut s = Self {
            dock,
            scale,
            wall,
            fallback: false,
            brightness: None,
            pane: Pane::None,
            reveal: Fade::default(),
            last_settings: Pane::Appearance,
            page: 0,
            pointer: Point::OUT,
            hover: Action::None,
            focused: Action::None,
            selected: Action::None,
            drag: None,
            target: None,
            merging: false,
            preview: None,
            blocked: false,
            pass_header: false,
            header_hits: Vec::new(),
            panel_hits: Vec::new(),
            glass: Glass::default(),
            light_left: true,
            light_right: true,
        };
        s.sample();
        s
    }
    pub fn fit(w: i32, h: i32, dpi: f32) -> f32 {
        dpi.min(w as f32 / 808.).min(h as f32 / 608.).max(0.2)
    }
    pub fn sample(&mut self) {
        let sample = |left: bool, prev: bool| {
            let fraction = if left { 104. } else { 365. } / self.dock.width;
            let (mut total, mut count) = (0., 0);
            let w = self.wall.width as f32;
            let height = (self.wall.height as f32 * 35. / self.dock.height).ceil() as i32;
            for y in (0..height.max(1)).step_by(3) {
                for t in 0..36 {
                    let u = fraction * t as f32 / 36.;
                    let [b, g, r, _] = self
                        .wall
                        .pixel((w * if left { u } else { 1. - u }) as i32, y);
                    total += 0.2126 * r as f32 + 0.7152 * g as f32 + 0.0722 * b as f32;
                    count += 1;
                }
            }
            total / (count as f32 * 255.) > if prev { 0.43 } else { 0.50 }
        };
        self.light_left = sample(true, self.light_left);
        self.light_right = sample(false, self.light_right)
    }
    pub fn show(&mut self, pane: Pane, shared: &Shared, toggle: bool) {
        let close = pane == Pane::None || (toggle && pane == self.pane && self.reveal.goal > 0.);
        if !close {
            if self.blocked {
                return;
            }
            self.pane = pane;
            self.page = 0;
            if pane.settings() {
                self.last_settings = pane;
            }
            self.preview = None;
            self.dock.leave();
        }
        self.panel_hits.clear();
        self.focused = Action::None;
        self.reveal.show(!close, shared.options.animate);
        if close && !self.reveal.moving() {
            self.pane = Pane::None
        }
    }
    pub fn suppress(&mut self, value: bool, opt: &Options) {
        if self.blocked == value {
            return;
        }
        self.blocked = value;
        self.dock.leave();
        self.dock.advance(0., false);
        self.dock.reveal.show(!value && !opt.dock_auto_hide, false);
        self.pane = Pane::None;
        self.reveal.show(false, false);
        self.pointer = Point::OUT;
        self.hover = Action::None;
        self.focused = Action::None;
        self.drag = None;
        self.target = None;
        self.merging = false;
        self.preview = None;
        self.header_hits.clear();
        self.panel_hits.clear();
    }
    pub fn advance(&mut self, dt: f32, options: &Options) {
        self.dock.advance(dt, options.animate);
        if options.animate {
            self.reveal.step(dt)
        } else {
            self.reveal.value = self.reveal.goal;
        }
        if self.reveal.value == 0. && self.reveal.goal == 0. {
            self.pane = Pane::None;
            self.panel_hits.clear();
        }
    }
    pub fn visible_apps(&self, s: &Shared) -> usize {
        self.dock.count
            - if self.dock.overflow(s.apps.len()) {
                4
            } else {
                3
            }
    }
    pub fn slot(&self, i: usize, s: &Shared) -> Action {
        if i == 0 {
            Action::StartMenu
        } else if i == self.dock.count - 1 {
            Action::Bin
        } else if i == self.dock.settings() {
            Action::Settings
        } else if i > self.visible_apps(s) {
            Action::Pane(Pane::More)
        } else {
            Action::App(i - 1)
        }
    }
    pub fn pages(&self, s: &Shared) -> usize {
        if self.pane == Pane::Tray {
            s.tray.len().div_ceil(16).max(1)
        } else {
            s.apps
                .len()
                .saturating_sub(self.visible_apps(s))
                .div_ceil(8)
                .max(1)
        }
    }
    fn anchor_panel(&self, pane: Pane, s: &Shared) -> Rect {
        let d = self.dock;
        let h = pane.height(s.tray.len());
        let w = 362.;
        if pane.top() {
            let x = if pane == Pane::Tray && s.options.menu_bar {
                d.width - 357. - w * 0.5
            } else {
                d.width - w - 14.
            };
            rect(x.clamp(14., (d.width - w - 14.).max(14.)), 48., w, h)
        } else {
            let anchor = if pane.settings() {
                d.center(d.settings())
            } else if pane == Pane::More {
                d.center(d.count - 3)
            } else {
                d.width * 0.5
            };
            rect(
                (anchor - w / 2.).clamp(26., (d.width - w - 26.).max(26.)),
                d.plate().y - 50. - h,
                w,
                h,
            )
        }
    }
    pub fn panel_rect(&self, s: &Shared) -> Rect {
        let offset = if s.options.finish() == Finish::Liquid {
            0.
        } else {
            (1. - self.reveal.value) * if self.pane.top() { -13. } else { 20. }
        };
        self.anchor_panel(self.pane, s).offset(0., offset)
    }
    fn material(&self, s: &Shared, r: Rect, kind: glass::Kind, blur: bool) -> glass::Recipe {
        glass::Recipe::new(
            self.scale,
            r,
            kind,
            s.options.finish(),
            (!s.options.desktop).then_some(&self.wall),
            blur,
        )
    }
    pub fn warm(&mut self, s: &Shared, blur: bool) {
        if !s.options.desktop && self.wall.width == 1 {
            return;
        }
        self.glass
            .warm([Pane::Appearance, Pane::Controls].map(|pane| {
                self.material(
                    s,
                    self.anchor_panel(pane, s),
                    glass::Kind::Panel,
                    blur && s.options.finish() != Finish::Solid,
                )
            }));
    }
    pub fn hit(&self, p: Point, s: &Shared) -> Action {
        if self.blocked {
            return Action::None;
        }
        if s.options.menu_bar && !self.pass_header && p.y < 35. {
            return self
                .header_hits
                .iter()
                .rev()
                .find(|(r, _)| r.contains(p))
                .map_or(Action::None, |(_, a)| *a);
        }
        if self.pane != Pane::None && self.panel_rect(s).contains(p) {
            if self.reveal.goal == 1. && self.reveal.value >= 0.65 {
                return self
                    .panel_hits
                    .iter()
                    .rev()
                    .find(|(r, _)| r.contains(p))
                    .map_or(Action::None, |(_, a)| *a);
            }
            return Action::None;
        }
        if let Some(i) = self.dock.index(p) {
            return self.slot(i, s);
        }
        if self.dock.contains(p) {
            return Action::DockSpace;
        }
        Action::None
    }
    pub fn keyboard(&mut self, back: bool, s: &Shared) {
        let cycle = |current: Option<usize>, len: usize| match current {
            None if back => len - 1,
            None => 0,
            Some(i) if back => (i + len - 1) % len,
            Some(i) => (i + 1) % len,
        };
        if self.pane != Pane::None {
            if !self.panel_hits.is_empty() {
                let i = cycle(
                    self.panel_hits.iter().position(|&(_, a)| a == self.focused),
                    self.panel_hits.len(),
                );
                self.focused = self.panel_hits[i].1;
            }
        } else {
            let i = cycle(self.dock.hover, self.dock.count);
            self.dock
                .aim(Some(i), self.dock.center(i), s.options.zoom, true);
            self.focused = self.slot(i, s);
        }
    }
    pub fn draw(&mut self, c: &Canvas, s: &Shared, layer: Layer, blur: bool) {
        if layer == Layer::Preview {
            c.image(
                &self.wall,
                rect(0., 0., self.dock.width, self.dock.height),
                1.,
            );
        }
        if self.blocked {
            return;
        }
        if matches!(layer, Layer::Preview | Layer::Header) {
            self.header_hits.clear();
            if s.options.menu_bar {
                self.header(c, s);
            }
        }
        if matches!(layer, Layer::Preview | Layer::Dock) && self.dock.reveal.value > 0. {
            self.draw_dock(c, s, blur);
        }
        if matches!(layer, Layer::Preview | Layer::Panel) {
            self.panel_hits.clear();
            if self.pane != Pane::None && self.reveal.value > 0. {
                self.panel(c, s, blur);
            }
        }
    }
}
mod art;
pub mod sample;
