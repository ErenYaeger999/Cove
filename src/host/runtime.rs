use super::*;
use windows_sys::Win32::UI::Shell::{ABN_FULLSCREENAPP, ABN_POSCHANGED};

impl Cove {
    pub(super) fn new(
        s: Shared,
        dir: PathBuf,
        trial: bool,
        smoke: bool,
        allow_lease: bool,
    ) -> WinResult<Self> {
        let owner = Native::create(
            CLASS,
            "Cove",
            WS_POPUP,
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            Bounds::default(),
            null_mut(),
        )?;
        let h = owner.0;
        let (bus, rx) = Bus::new(h);
        let comp = Composition::new().ok();
        let effects = comp.as_ref().is_some_and(Composition::enabled);
        let services = (!smoke).then(|| Services::start(&bus, &dir, !trial));
        let now = now();
        let mut due = Due::default();
        if s.options.auto_check_updates && !trial {
            due.update = now + 30000
        }
        let order = if smoke {
            Order::default()
        } else {
            Order::load(&dir)
        };
        let mut app = Self {
            views: Vec::new(),
            cards: None,
            tip: None,
            menu: None,
            mouse: None,
            hooks: (!smoke).then(|| events::Hooks::new(h)),
            _bin: (!smoke).then(|| image::BinNotifications::subscribe(h, BIN_CHANGED)),
            tray: None,
            indicator: (!trial).then(|| tray::Indicator::add(h, pump::icon())),
            lease: taskbar::Lease::default(),
            comp,
            effects,
            owner,
            services,
            bus,
            rx,
            dir,
            pending_wallpaper: None,
            trial,
            smoke,
            created: tray::created(),
            s,
            raw: vec![],
            order,
            outputs: vec![],
            bluetooth: vec![],
            games: HashSet::new(),
            alerts: HashMap::new(),
            due,
            stamp: now,
            serial: 0,
            quick_id: 0,
            outputs_pending: false,
            output_again: false,
            frame_time: std::time::Instant::now(),
            frames: 0,
            press: None,
            pos: POINT {
                x: i32::MIN,
                y: i32::MIN,
            },
            last_buttons: false,
            ignore_click_until: 0,
            retry: None,
            running: true,
            exit_code: 0,
            allow_lease,
        };
        app.rebuild()?;
        Ok(app)
    }
    pub(super) fn rebuild(&mut self) -> WinResult<()> {
        self.cancel();
        self.dismiss();
        self.mouse = None;
        self.views.clear();
        let desktop = self.s.options.desktop;
        let mut screens = Screen::list(desktop && self.s.options.all_screens);
        if screens.is_empty() {
            return Err(WinError::from_hresult(windows::Win32::Foundation::E_FAIL));
        }
        if self.smoke && desktop {
            let b = Bounds::new(-29800, -29800, 1200, 760);
            screens.truncate(1);
            screens[0].bounds = b;
            screens[0].work = b;
            screens[0].scale = 1.;
        }
        for screen in screens {
            let mut v = if desktop {
                View::desktop(screen, &self.s, self.comp.as_ref(), self.trial)?
            } else {
                View::preview(screen, &self.s, self.smoke)?
            };
            let hwnd = v.main() as isize;
            v.drop_target = files::Registration::new(hwnd as HWND, move |event| {
                pump::push(Input::Drop(hwnd, event))
            })
            .ok();
            v.edges(&self.s, self.lease.running(), true);
            v.zones(&self.s);
            self.views.push(v);
        }
        self.sync_mouse();
        self.wallpaper();
        self.visibility();
        self.paint()?;
        self.due.taskbar = now() + 240;
        self.due.edges = now() + 480;
        self.due.pointer = 0;
        Ok(())
    }
    pub(super) fn sync_mouse(&mut self) {
        if !self.trial && self.s.options.desktop && self.s.options.click_to_show_desktop {
            if self.mouse.is_none() {
                self.mouse = gestures::Mouse::new(self.owner.0);
            }
            if self.mouse.is_none() {
                self.s.options.click_to_show_desktop = false;
                self.warn("鼠标输入当前由其他组件使用，未能启用桌面单击手势。")
            }
        } else {
            self.mouse = None
        }
    }
    fn changed_display(&self) -> bool {
        if !self.s.options.desktop || self.smoke {
            return false;
        }
        let screens = Screen::list(self.s.options.all_screens);
        !screens.is_empty()
            && (screens.len() != self.views.len()
                || screens.into_iter().zip(&self.views).any(|(a, b)| {
                    let b = &b.screen;
                    a.monitor != b.monitor
                        || a.bounds != b.bounds
                        || a.scale != b.scale
                        || a.primary != b.primary
                        || a.device != b.device
                }))
    }
    pub(super) fn edges(&mut self, force: bool) {
        for v in &mut self.views {
            let before = v.area;
            v.edges(&self.s, self.lease.running(), force);
            if v.area != before {
                v.zones(&self.s);
                v.top = true
            }
        }
    }
    pub(super) fn release(&mut self) -> bool {
        self.tray = None;
        self.s.tray.clear();
        self.s.tray_enabled = false;
        self.due.tray = NEVER;
        self.retry = None;
        self.mark(ALL);
        let ok = self.lease.release();
        if let Some(icon) = &self.indicator {
            icon.refresh()
        }
        ok
    }
    fn taskbar(&mut self) {
        self.due.taskbar = NEVER;
        if self.trial {
            return;
        }
        if !self.s.options.desktop || !self.s.options.hide_taskbar {
            if self.tray.is_some() || self.lease.running() || self.lease.lost() {
                self.release();
                self.edges(true)
            }
            return;
        }
        if !self.allow_lease || self.lease.lost() {
            self.fail_lease();
            return;
        }
        if self.views.iter().any(|v| v.scene.blocked) || taskbar::explorer_tray().is_null() {
            self.due.taskbar = now() + 1500;
            return;
        }
        if !self.lease.running() {
            // A successfully submitted interactive first frame precedes any hide.
            if self.views.iter().any(|v| !v.edge_ok) {
                self.edges(true);
            }
            if !self.lease.acquire(self.s.options.all_screens) {
                self.fail_lease();
                return;
            }
            self.edges(true);
            self.due.edges = now() + 600;
            self.due.taskbar = now() + 450;
            return;
        }
        if self.tray.as_ref().is_none_or(|t| !t.available()) {
            self.tray = None;
            self.tray = tray::Tray::start(self.owner.0, TRAY_CHANGED, &self.dir);
            self.s.tray_enabled = self.tray.is_some();
            self.due.tray = now() + 180;
            self.mark(HEADER | PANEL);
            if self.tray.is_none() {
                self.due.taskbar = now() + 15000;
            }
        }
    }
    fn fail_lease(&mut self) {
        self.s.options.hide_taskbar = false;
        let ok = self.release();
        self.edges(true);
        self.save();
        self.warn(if ok {
            "未能维持任务栏隐藏，已恢复 Windows 任务栏。"
        } else {
            "任务栏恢复尚未确认，请运行 Cove.exe --restore-taskbar 重试。"
        })
    }
    pub(super) fn rescan_tray(&mut self) {
        if let Some(tray) = &mut self.tray {
            self.s.tray = tray.snapshot();
            for v in &mut self.views {
                if v.scene.pane == Pane::Tray {
                    v.scene.page = v.scene.page.min(v.scene.pages(&self.s) - 1)
                }
                v.dirty |= HEADER | PANEL;
            }
        }
    }
    pub(super) fn request(&mut self, req: Request) {
        match req {
            Request::Quit => self.running = false,
            Request::Restore(response) => {
                if self.trial {
                    return;
                }
                self.s.options.hide_taskbar = false;
                let restored = self.release() && taskbar::recover(&self.dir);
                self.allow_lease = restored;
                self.edges(true);
                let result = taskbar::restore_preference(&self.dir, restored);
                if let Some(tx) = response {
                    let _ = tx.send(result as u8);
                } else if result != 0 {
                    self.warn("任务栏或偏好恢复未完成，请稍后重试。")
                }
            }
            other => {
                let i = self.target(cursor());
                let pane = match other {
                    Request::Controls => Pane::Controls,
                    Request::Tray => Pane::Tray,
                    _ => self.views[i].scene.last_settings,
                };
                self.reveal(i, pane, false)
            }
        }
    }
    pub(super) fn suppress(&mut self, i: usize, hidden: bool) {
        if self.views[i].scene.blocked == hidden {
            return;
        }
        if hidden {
            if self.cards.as_ref().is_some_and(|v| v.view == i) {
                self.close_cards()
            }
            if self.menu.as_ref().is_some_and(|m| m.view == i) {
                self.menu = None
            }
            if self.press.as_ref().is_some_and(|p| p.view == i) {
                self.cancel()
            }
            if self.retry.as_ref().is_some_and(|p| p.view == i) {
                self.retry = None
            }
            self.tip = None;
        }
        let v = &mut self.views[i];
        v.file_target = None;
        v.scene.suppress(hidden, &self.s.options);
        v.trigger = RevealTrigger::default();
        v.corner = Corner::default();
        v.hover_since = 0;
        v.zones(&self.s);
        if hidden {
            v.hide()
        }
        v.dirty = ALL;
        v.top = !hidden;
        self.due.pointer = 0;
    }
    pub(super) fn visibility(&mut self) {
        if !self.s.options.desktop {
            self.due.visibility = NEVER;
            return;
        }
        let screens = self
            .views
            .iter()
            .map(|v| v.screen.clone())
            .collect::<Vec<_>>();
        let states = visibility::read(&screens, &self.games);
        for (i, state) in states.iter().enumerate() {
            self.suppress(i, state.hidden())
        }
        self.due.visibility = now()
            + if states.iter().any(|v| v.hidden()) {
                650
            } else {
                2100
            };
    }
    fn event(&mut self, m: Msg) -> WinResult<()> {
        let t = self.stamp;
        if m.msg == self.created && self.created != 0 {
            if m.h == self.owner.0 {
                if let Some(indicator) = &self.indicator {
                    indicator.refresh()
                }
                self.due.edges = t + 350;
                self.due.taskbar = t + 800;
                self.due.windows = t + 75;
            }
            return Ok(());
        }
        if self
            .hooks
            .as_ref()
            .is_some_and(|h| h.shell == m.msg && m.msg != 0)
        {
            if m.w as u32 == (HSHELL_REDRAW | 0x8000) {
                self.alerts.insert(m.l, os::pid(m.l as HWND));
                self.project()
            }
            self.due.windows = self.due.windows.min(t + 110);
            self.due.visibility = self.due.visibility.min(t + 16);
            return Ok(());
        }
        match m.msg {
            events::WAKE => {
                let flags = events::Hooks::take();
                if flags & events::GEOMETRY != 0 {
                    self.due.visibility = self.due.visibility.min(t + 22)
                }
                if flags & events::PROGRAMS != 0 {
                    self.due.windows = self.due.windows.min(t + 105)
                }
            }
            edges::APPBAR_MSG => match m.w as u32 {
                ABN_FULLSCREENAPP => self.due.visibility = t,
                ABN_POSCHANGED => self.due.edges = self.due.edges.min(t + 180),
                _ => (),
            },
            BIN_CHANGED => self.due.bin = self.due.bin.min(t + 170),
            TRAY_CHANGED => self.due.tray = self.due.tray.min(t + 80),
            tray::CALLBACK if m.h == self.owner.0 => {
                let p = cursor();
                let i = self.target(p);
                match m.l as u32 {
                    WM_LBUTTONUP => self.request(Request::Settings),
                    WM_RBUTTONUP => self.settings_menu(i, p, false),
                    _ => (),
                }
            }
            WM_CLOSE => {
                if self
                    .menu
                    .as_ref()
                    .is_some_and(|menu| menu.panel.window.0 == m.h)
                {
                    self.menu = None;
                } else if self.cards.as_ref().is_some_and(|c| c.window.0 == m.h) {
                    self.close_cards();
                } else if m.h == self.owner.0 || self.views.iter().any(|v| v.owns(m.h)) {
                    self.running = false
                }
            }
            WM_DISPLAYCHANGE => {
                self.due.desktop = t + 320;
                self.due.visibility = t + 35;
            }
            WM_SETTINGCHANGE | WM_THEMECHANGED | WM_DWMCOMPOSITIONCHANGED => {
                if m.h == self.owner.0 {
                    self.due.edges = t + 180;
                    self.due.check = t + 200;
                    if m.w as u32 == SPI_SETDESKWALLPAPER || m.w == 0 {
                        self.due.wall = t + 360
                    }
                }
            }
            WM_POWERBROADCAST | WM_DEVICECHANGE => {
                if m.h == self.owner.0 {
                    self.due.check = t;
                    self.due.desktop = t + 520;
                    self.refresh_status(true);
                    if m.msg == WM_POWERBROADCAST {
                        self.due.visibility = t + 45;
                        self.due.taskbar = t + 720
                    }
                }
            }
            WM_INPUTLANGCHANGE | WM_TIMECHANGE => self.due.check = 0,
            WM_DPICHANGED | WM_MOVE | WM_SIZE => {
                if self.views.iter().any(|v| v.main() == m.h && v.normal()) {
                    let v = &mut self.views[0];
                    if v.resize(&self.s) {
                        self.due.wall = t + 170;
                    }
                    v.zones(&self.s);
                    if let Some(screen) =
                        Screen::read(unsafe { MonitorFromWindow(m.h, MONITOR_DEFAULTTONEAREST) })
                        && screen.device != v.screen.device
                    {
                        v.screen = screen;
                        if v.scene.pane == Pane::Controls {
                            self.quick(0, true)
                        }
                    }
                } else if m.msg == WM_DPICHANGED {
                    self.due.desktop = t + 320
                }
            }
            WM_PAINT => {
                if let Some(v) = self
                    .views
                    .iter_mut()
                    .find(|v| v.normal() && v.main() == m.h)
                {
                    v.dirty = ALL;
                } else if let Some(c) = self.cards.as_mut().filter(|c| c.window.0 == m.h) {
                    c.paint(&self.s)?
                }
            }
            WM_CAPTURECHANGED | WM_CANCELMODE => {
                if self.press.is_some() && unsafe { GetCapture().is_null() } {
                    self.cancel()
                }
                if let Some(menu) = &mut self.menu {
                    menu.drag = None;
                    menu.pressed = None
                }
            }
            WM_ACTIVATEAPP if m.w == 0 => {
                // Delivery can be deferred while a file picker or a native menu
                // runs. Never dismiss a replacement panel after focus returns.
                let foreground = unsafe { GetForegroundWindow() };
                if !self.smoke && !foreground.is_null() && os::pid(foreground) != std::process::id()
                {
                    if self.retry.is_none() {
                        self.menu = None
                    }
                    if self.s.options.desktop && self.press.is_none() {
                        let preserve_tray =
                            self.retry.is_some() || os::class(foreground) == "#32768";
                        for i in 0..self.views.len() {
                            if !preserve_tray || self.views[i].scene.pane != Pane::Tray {
                                self.close(i)
                            }
                        }
                        self.ignore_click_until = self.ignore_click_until.max(t + 300);
                    }
                }
                self.due.visibility = t + 20
            }
            WM_KEYDOWN => self.keypress(m),
            WM_LBUTTONDOWN | WM_LBUTTONUP | WM_LBUTTONDBLCLK | WM_RBUTTONUP | WM_MBUTTONUP
            | WM_MOUSEMOVE | WM_MOUSEWHEEL | WM_CONTEXTMENU => self.mouse_event(m),
            _ => (),
        }
        Ok(())
    }
    pub(super) fn receive(&mut self) -> WinResult<()> {
        while let Some(event) = pump::pop() {
            match event {
                Input::Quit => self.running = false,
                Input::Session(req) => self.request(req),
                Input::Raw(packet) => {
                    let blocked = !self.empty() || self.stamp < self.ignore_click_until;
                    if let Some(mouse) = &mut self.mouse {
                        let b = self.bus.clone();
                        mouse.observe(packet, blocked, move |check| {
                            b.send(Notice::Desktop(check));
                        });
                    }
                }
                Input::Window(m) => self.event(m)?,
                Input::Drop(h, drop) => {
                    if let Some(v) = self
                        .views
                        .iter_mut()
                        .find(|v| v.main() as isize == h && !v.scene.blocked)
                    {
                        v.file_target = match drop {
                            files::DropEvent::Over(key) => key,
                            files::DropEvent::Failed => None,
                        };
                        v.scene.target = v
                            .file_target
                            .as_ref()
                            .and_then(|key| self.s.apps.iter().position(|a| &a.key == key));
                        v.dirty |= BODY;
                        self.close_cards();
                    }
                }
            }
            if !self.running {
                break;
            }
        }
        while let Ok(n) = self.rx.try_recv() {
            self.notice(n)
        }
        Ok(())
    }
}

impl Cove {
    fn periodic(&mut self) {
        let date = Date::now();
        if date != self.s.date {
            self.s.date = date;
            self.mark(HEADER | PANEL)
        }
        let input = devices::input();
        if self.s.status.input != input {
            self.s.status.input = input;
            self.mark(HEADER | PANEL)
        }
        let fx = self.comp.as_ref().is_some_and(Composition::enabled);
        if fx != self.effects {
            self.effects = fx;
            self.mark(BODY | PANEL)
        }
        if self.lease.lost() {
            self.fail_lease()
        }
        if self.tray.as_ref().is_some_and(|v| !v.available()) {
            self.due.taskbar = 0;
        }
        self.due.check = self.stamp + 1000;
    }
    pub(super) fn paint(&mut self) -> WinResult<()> {
        let mut updated = false;
        for v in &mut self.views {
            if v.dirty == 0 && !v.top {
                continue;
            }
            v.paint(&self.s, self.effects)?;
            updated = true;
        }
        self.frames += updated as u64;
        Ok(())
    }
    pub(super) fn frame(&mut self) -> WinResult<()> {
        let t = std::time::Instant::now();
        let dt = t
            .duration_since(self.frame_time)
            .as_secs_f32()
            .clamp(0.001, 0.032);
        self.frame_time = t;
        let mut active = false;
        for v in &mut self.views {
            if v.scene.blocked {
                continue;
            }
            let before = v.scene.dock;
            if before.moving() {
                v.dirty |= BODY
            }
            if v.scene.reveal.moving() {
                v.dirty |= PANEL
            }
            if before.moving() || v.scene.reveal.moving() {
                v.scene.advance(dt, &self.s.options);
                if (before.reveal.value >= 0.65) != (v.scene.dock.reveal.value >= 0.65) {
                    v.zones(&self.s)
                }
                active |= v.scene.dock.moving() || v.scene.reveal.moving();
            }
        }
        self.paint()?;
        self.due.frame = if active { self.stamp + 15 } else { NEVER };
        Ok(())
    }
    pub(super) fn tick(&mut self) -> WinResult<()> {
        let t = self.stamp;
        if self.due.desktop <= t {
            self.due.desktop = NEVER;
            if self.changed_display() {
                self.rebuild()?
            } else {
                self.edges(false)
            }
        }
        if self.due.visibility <= t {
            self.visibility()
        }
        if self.due.windows <= t {
            self.due.windows = NEVER;
            self.notice_feed(events::WINDOWS)
        }
        if self.due.edges <= t {
            self.due.edges = NEVER;
            self.edges(false);
        }
        if self.due.bin <= t {
            self.due.bin = NEVER;
            self.notice_feed(events::RECYCLE)
        }
        if self.due.wall <= t {
            self.due.wall = NEVER;
            self.wallpaper()
        }
        if self.due.tray <= t {
            self.due.tray = NEVER;
            self.rescan_tray()
        }
        if self.due.taskbar <= t {
            self.taskbar()
        }
        if self.due.check <= t {
            self.periodic()
        }
        if self.due.update <= t {
            self.due.update = NEVER;
            self.check()
        }
        if self.due.quick <= t {
            self.due.quick = NEVER;
            if let Some(i) = self
                .views
                .iter()
                .position(|v| v.scene.pane == Pane::Controls && v.scene.reveal.goal > 0.)
            {
                self.quick(i, false)
            }
        }
        if self.due.pointer <= t {
            self.pointer(cursor())
        }
        if self.due.frame <= t
            || self.due.frame == NEVER
                && self
                    .views
                    .iter()
                    .any(|v| v.dirty != 0 || v.scene.dock.moving() || v.scene.reveal.moving())
        {
            self.frame()?
        }
        Ok(())
    }
    pub(super) fn run(&mut self, handles: &[HANDLE]) -> WinResult<i32> {
        while self.running {
            self.stamp = now();
            self.receive()?;
            if !self.running {
                break;
            }
            self.tick()?;
            let wait = self.due.nearest().saturating_sub(now()).min(2000) as u32;
            pump::idle(self.due.frame == NEVER && self.empty());
            pump::wait(handles, wait)?;
        }
        pump::idle(false);
        self.cancel();
        self.close_all();
        self.tray = None;
        self.views.clear();
        if !self.lease.release() {
            return Ok(1);
        }
        Ok(self.exit_code)
    }
}
