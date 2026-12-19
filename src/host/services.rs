use super::*;
pub(super) enum Notice {
    Feed(events::Update),
    Media(Option<media::Track>),
    Status(Status),
    Session(Request),
    Desktop(gestures::Probe),
    Light(String, u64, Option<Light>),
    Wall(u64, Image, bool),
    Release(Release),
    Output(audio::Applied),
    Outputs(u64, Vec<audio::Device>),
    Bluetooth(u64, Vec<String>),
}
#[derive(Clone)]
pub(super) struct Bus {
    tx: mpsc::Sender<Notice>,
    hwnd: isize,
}
impl Bus {
    pub fn new(h: HWND) -> (Self, mpsc::Receiver<Notice>) {
        let (tx, rx) = mpsc::channel();
        (
            Self {
                tx,
                hwnd: h as isize,
            },
            rx,
        )
    }
    pub fn send(&self, n: Notice) -> bool {
        self.tx.send(n).is_ok() && unsafe { PostMessageW(self.hwnd as HWND, NOTIFY, 0, 0) != 0 }
    }
    pub fn work(&self, f: impl FnOnce() -> Notice + Send + 'static) {
        let bus = self.clone();
        thread::spawn(move || {
            let _com = Apartment::init(false);
            bus.send(f());
        });
    }
}
pub(super) struct Services {
    pub feed: events::Feed,
    pub devices: devices::Devices,
    pub media: media::Media,
    pub light: Lighting,
    pub wall: mpsc::Sender<Wall>,
}
pub(super) struct Wall {
    pub id: u64,
    pub path: Option<PathBuf>,
    pub w: u32,
    pub h: u32,
}
impl Services {
    pub fn start(bus: &Bus, dir: &Path, live: bool) -> Self {
        let b = bus.clone();
        let feed = events::Feed::start(dir.to_owned(), move |data| {
            b.send(Notice::Feed(data));
        });
        let b = bus.clone();
        let devices = devices::Devices::start(move |data| {
            b.send(Notice::Status(data));
        });
        let b = bus.clone();
        let media = media::Media::start(move |data| {
            b.send(Notice::Media(data));
        });
        let b = bus.clone();
        let light = Lighting::start(move |display, id, state| {
            b.send(Notice::Light(display, id, state));
        });
        if live {
            let b = bus.clone();
            session::listen(move |req| b.send(Notice::Session(req)));
        }
        let b = bus.clone();
        let (wall, rx) = mpsc::channel::<Wall>();
        thread::spawn(move || {
            let _com = Apartment::init(false);
            while let Ok(mut request) = rx.recv() {
                for latest in rx.try_iter() {
                    request = latest
                }
                let Wall { id, path, w, h } = request;
                let selected = path.as_ref().and_then(|p| image::wallpaper(p, w, h).ok());
                let fallback = path.is_some() && selected.is_none();
                let pic = selected
                    .or_else(|| image::system_path().and_then(|p| image::wallpaper(&p, w, h).ok()))
                    .unwrap_or_else(|| ui::sample::waves(w.min(1920), h.min(1200)));
                if !b.send(Notice::Wall(id, pic, fallback)) {
                    break;
                }
            }
        });
        Self {
            feed,
            devices,
            media,
            light,
            wall,
        }
    }
}
impl Cove {
    pub(super) fn wallpaper(&mut self) {
        let id = self.next();
        let desktop = self.s.options.desktop;
        let Some(work) = &self.services else { return };
        // Desktop needs only a thumbnail and the tones of the two header regions.
        // The preview samples its wallpaper at the actual pixel positions.
        let v = &self.views[0];
        let scale = if desktop {
            (960. / v.area.w() as f32).min(1.)
        } else {
            1.
        };
        let w = (v.area.w() as f32 * scale).round().max(1.) as u32;
        let h = (v.area.h() as f32 * scale).round().max(1.) as u32;
        for v in &mut self.views {
            v.wall_id = id;
        }
        let _ = work.wall.send(Wall {
            id,
            path: self
                .pending_wallpaper
                .clone()
                .or_else(|| self.s.options.wallpaper_path.clone()),
            w,
            h,
        });
    }
    pub(super) fn query_outputs(&mut self) {
        if self.outputs_pending {
            self.output_again = true;
            return;
        }
        self.outputs_pending = true;
        let id = self.quick_id;
        self.bus
            .work(move || Notice::Outputs(id, audio::outputs().unwrap_or_default()))
    }
    pub(super) fn quick(&mut self, i: usize, opening: bool) {
        if self.smoke {
            return;
        }
        if opening {
            self.quick_id = self.next();
            self.bluetooth.clear();
            self.outputs.clear();
            self.s.status.device.clear();
            let id = self.next();
            let v = &mut self.views[i];
            v.light = None;
            v.light_id = id;
            v.scene.brightness = None;
            if let Some(work) = &self.services {
                work.light.read(&v.screen.device, id)
            }
        }
        self.refresh_status(true);
        self.query_outputs();
        let id = self.quick_id;
        self.bus
            .work(move || Notice::Bluetooth(id, devices::connected()));
        self.due.quick = now() + 10000;
    }
    pub(super) fn check(&mut self) {
        if self.s.release == Release::Checking || self.smoke {
            return;
        }
        self.s.release = Release::Checking;
        self.mark(PANEL | BODY);
        self.due.update = if self.s.options.auto_check_updates {
            now() + 86400000
        } else {
            NEVER
        };
        self.bus.work(|| Notice::Release(release::check()));
    }
    pub(super) fn project(&mut self) {
        let mut items = self.raw.clone();
        for a in &mut items {
            for w in &mut a.windows {
                if w.active {
                    self.alerts.remove(&w.hwnd);
                }
                w.alert = self.alerts.get(&w.hwnd) == Some(&w.pid);
            }
        }
        let apps = self.order.project(&items);
        if apps == self.s.apps {
            return;
        }
        let change = apps.len() != self.s.apps.len()
            || apps
                .iter()
                .zip(&self.s.apps)
                .any(|(a, b)| a.key != b.key || a.pin != b.pin);
        if change {
            if self
                .press
                .as_ref()
                .is_some_and(|p| matches!(p.action, Action::App(_)))
            {
                self.cancel()
            }
            self.close_cards()
        }
        if let Some(c) = &self.cards
            && !apps.iter().any(|a| a == &c.app)
        {
            self.close_cards()
        }
        self.s.apps = apps;
        for v in &mut self.views {
            v.scene.dock.layout(self.s.apps.len(), &self.s.options);
            v.scene.page = v.scene.page.min(v.scene.pages(&self.s) - 1);
            v.dirty |= BODY | PANEL;
            if change {
                v.zones(&self.s)
            }
        }
    }
    pub(super) fn notice(&mut self, n: Notice) {
        match n {
            Notice::Feed(events::Update::Apps(apps)) => {
                self.alerts.retain(|h, pid| {
                    apps.iter()
                        .any(|a| a.windows.iter().any(|w| w.hwnd == *h && w.pid == *pid))
                });
                self.raw = apps;
                self.project()
            }
            Notice::Feed(events::Update::Icons(icons)) => {
                self.s.icons = icons;
                self.mark(BODY | PANEL)
            }
            Notice::Feed(events::Update::Bin(full)) => {
                self.s.bin_full = full;
                self.mark(BODY)
            }
            Notice::Feed(events::Update::Games(set)) => {
                self.games = set;
                self.due.visibility = 0;
            }
            Notice::Media(track) => {
                self.s.track = track;
                self.tip = None;
                self.mark(HEADER | PANEL)
            }
            Notice::Status(mut s) => {
                if s.output != self.s.status.output
                    && self.views.iter().any(|v| v.scene.pane == Pane::Controls)
                {
                    self.query_outputs()
                }
                s.input = devices::input();
                s.device = self.s.status.device.clone();
                if self.s.status != s {
                    self.s.status = s;
                    self.mark(HEADER | PANEL)
                }
            }
            Notice::Light(device, id, light) => {
                for v in &mut self.views {
                    if v.light_id == id && v.screen.device == device {
                        v.scene.brightness = light.as_ref().map(|l| l.level);
                        v.light = light.clone();
                        v.dirty |= PANEL;
                    }
                }
            }
            Notice::Wall(id, pic, fallback) => {
                if !self.views.iter().any(|v| v.wall_id == id) {
                    return;
                }
                if let Some(path) = self.pending_wallpaper.take() {
                    if fallback {
                        self.warn("无法读取这张图片，已保留之前的壁纸。");
                        self.wallpaper();
                        return;
                    }
                    self.s.options.wallpaper_path = Some(path);
                    self.save();
                }
                for v in &mut self.views {
                    if v.wall_id == id {
                        v.scene.wall = pic.clone();
                        v.scene.fallback = fallback;
                        v.scene.sample();
                        v.dirty = ALL;
                    }
                }
            }
            Notice::Release(r) => {
                let t = Date::now();
                self.s.checked = format!("{}月{}日  {:02}:{:02}", t.month, t.day, t.hour, t.minute);
                self.s.release = r;
                self.mark(BODY | PANEL);
            }
            Notice::Output(result) => {
                self.refresh_status(true);
                self.query_outputs();
                match result {
                    audio::Applied::Complete => (),
                    audio::Applied::Partial => {
                        self.warn("系统和媒体的默认输出尚未一致，请重新选择设备。")
                    }
                    audio::Applied::Failed => {
                        self.warn("无法切换音频输出，请使用 Windows 声音设置。")
                    }
                }
            }
            Notice::Outputs(id, items) => {
                self.outputs_pending = false;
                if self.output_again {
                    self.output_again = false;
                    self.query_outputs()
                } else if id == self.quick_id {
                    self.outputs = items;
                    self.mark(PANEL)
                }
            }
            Notice::Bluetooth(id, items) => {
                if id == self.quick_id {
                    self.s.status.device = items.first().cloned().unwrap_or_default();
                    self.bluetooth = items;
                    self.mark(PANEL)
                }
            }
            Notice::Desktop(check) => {
                if self.mouse.as_mut().is_some_and(|m| m.accept(&check))
                    && self.empty()
                    && self.stamp >= self.ignore_click_until
                    && self
                        .views
                        .iter()
                        .any(|v| v.area.contains(check.p) && !v.scene.blocked)
                {
                    gestures::shortcut(false);
                }
            }
            Notice::Session(request) => self.request(request),
        }
    }
}
