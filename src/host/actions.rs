use super::*;
fn choose(owner: HWND) -> WinResult<PathBuf> {
    use std::os::windows::ffi::OsStringExt;
    use windows::{
        Win32::{
            Foundation::HWND as Window,
            System::Com::{CLSCTX_INPROC_SERVER, CoCreateInstance, CoTaskMemFree},
            UI::Shell::{Common::COMDLG_FILTERSPEC, *},
        },
        core::w,
    };
    unsafe {
        let dialog: IFileOpenDialog =
            CoCreateInstance(&FileOpenDialog, None, CLSCTX_INPROC_SERVER)?;
        dialog.SetTitle(w!("选择 Cove 壁纸"))?;
        dialog.SetOptions(
            FOS_FILEMUSTEXIST | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR | FOS_DONTADDTORECENT,
        )?;
        dialog.SetFileTypes(&[
            COMDLG_FILTERSPEC {
                pszName: w!("图像文件"),
                pszSpec: w!("*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.tiff;*.heic;*.avif"),
            },
            COMDLG_FILTERSPEC {
                pszName: w!("所有文件"),
                pszSpec: w!("*.*"),
            },
        ])?;
        dialog.Show(Some(Window(owner)))?;
        let path = dialog.GetResult()?.GetDisplayName(SIGDN_FILESYSPATH)?;
        let result = std::ffi::OsString::from_wide(path.as_wide());
        CoTaskMemFree(Some(path.0.cast()));
        Ok(result.into())
    }
}
impl Cove {
    pub(super) fn popup(&mut self, i: usize, p: POINT, list: List, above: bool, keyboard: bool) {
        if self.views[i].scene.blocked {
            return;
        }
        self.dismiss();
        self.cancel();
        let v = &mut self.views[i];
        v.scene.dock.leave();
        v.dirty |= BODY;
        self.menu = Popup::new(list, i, v, p, above, keyboard, !self.smoke).ok();
        self.ignore_click_until = now() + 280;
    }
    pub(super) fn settings_menu(&mut self, i: usize, p: POINT, keyboard: bool) {
        let list = List::settings(&self.s, &self.order, !shell::hidden(&self.dir).is_empty());
        self.popup(i, p, list, p.y > self.views[i].area.bottom - 170, keyboard)
    }
    fn header_menu(&mut self, i: usize) {
        let keyboard = self.views[i].scene.dock.keyboard;
        let p = self.at(i, Point { x: 20., y: 35. });
        self.close(i);
        self.popup(i, p, List::header(), false, keyboard);
    }
    fn start_menu(&mut self, i: usize) {
        self.close_all();
        // Windows routes SC_TASKLIST to the system Start menu. Queue the
        // command on our window so the Dock can release capture first.
        if !self.smoke
            && unsafe { PostMessageW(self.views[i].main(), WM_SYSCOMMAND, SC_TASKLIST as usize, 0) }
                == 0
        {
            self.warn("无法打开 Windows 开始菜单。")
        }
    }
    pub(super) fn tray_menu(&mut self, i: usize, p: POINT, key: Option<&str>) {
        let item = key.and_then(|k| self.s.tray.iter().find(|v| v.key == k));
        let pins = self
            .tray
            .as_ref()
            .is_some_and(|t| !t.layout.pinned.is_empty());
        let list = List::tray(item, self.views[i].scene.pane == Pane::Tray, pins);
        self.popup(i, p, list, false, false);
    }
    pub(super) fn tray_action(
        &mut self,
        i: usize,
        id: &str,
        btn: tray::Button,
        p: POINT,
        fallback: bool,
    ) {
        self.tip = None;
        let success = self
            .tray
            .as_ref()
            .is_some_and(|tray| tray.click(id, btn, p));
        if btn == tray::Button::Right && fallback {
            if success {
                self.retry = Some(Retry {
                    view: i,
                    key: id.to_string(),
                    point: p,
                    when: now() + 650,
                });
            } else {
                self.tray_menu(i, p, Some(id))
            }
        } else if !success {
            self.warn("没有收到这个托盘图标的响应，请刷新托盘图标后重试。")
        } else if btn != tray::Button::Right {
            self.close(i)
        }
    }
    pub(super) fn context(
        &mut self,
        i: usize,
        action: Action,
        p: POINT,
        shift: bool,
        ctrl: bool,
        keyboard: bool,
    ) {
        if self.views[i].scene.blocked {
            return;
        }
        match action {
            Action::App(n) if n < self.s.apps.len() => {
                let a = &self.s.apps[n];
                if shift && !a.group() && !keyboard {
                    self.native(i, &a.clone(), p)
                } else {
                    let list = List::dock(a, &self.s, &self.order);
                    let dock = self.views[i].scene.dock;
                    let p = if dock.contains(self.views[i].point(p)) {
                        self.at(
                            i,
                            Point {
                                x: dock.center(n + 1),
                                y: dock.plate().y.min(dock.tile(n + 1).y),
                            },
                        )
                    } else {
                        p
                    };
                    self.popup(i, p, list, true, keyboard)
                }
            }
            Action::Tray(n) | Action::Pin(n) if n < self.s.tray.len() => {
                let id = self.s.tray[n].key.clone();
                if ctrl || keyboard {
                    self.tray_menu(i, p, Some(&id))
                } else {
                    self.tray_action(i, &id, tray::Button::Right, p, true)
                }
            }
            Action::Pane(Pane::Tray) => self.tray_menu(i, p, None),
            Action::None if self.views[i].scene.pane == Pane::Tray => self.tray_menu(i, p, None),
            Action::Status(tile) => self.open_url(tile.spec().2),
            _ => self.settings_menu(i, p, keyboard),
        }
    }
    fn native(&mut self, i: usize, a: &App, p: POINT) {
        self.dismiss();
        self.cancel();
        if shell::shell_menu(self.views[i].main(), p, a).is_err() {
            self.warn("Windows 未能打开此应用的原生菜单。")
        }
        self.due.visibility = 0;
    }
    fn current(&self, a: &App) -> bool {
        self.s.apps.iter().any(|item| {
            item.key == a.key && item.pin == a.pin
                || item
                    .members
                    .iter()
                    .any(|m| m.key == a.key && m.pin == a.pin)
        })
    }
    pub(super) fn start(&mut self, a: &App, files: &[PathBuf]) {
        self.close_all();
        if !self.smoke && self.current(a) && !shell::start(a, files, self.owner.0) {
            self.warn("此应用当前无法启动或接收文件。")
        }
    }
    pub(super) fn cards(&mut self, i: usize, n: usize, pinned: bool) {
        if self.views[i].scene.blocked
            || self
                .s
                .apps
                .get(n)
                .is_none_or(|a| !a.group() && !a.running())
        {
            return;
        }
        self.close_cards();
        self.tip = None;
        self.close(i);
        let v = &mut self.views[i];
        if let Ok(c) = cards::Cards::new(i, v, n, &self.s, pinned) {
            v.scene.preview = Some(n);
            v.preview_until = now() + 420;
            v.dirty |= BODY;
            self.cards = Some(c)
        }
    }
    pub(super) fn select(&mut self, i: usize, a: &App, toggle: bool) {
        if !self.current(a) {
            return;
        }
        if a.group() || a.windows.len() > 1 {
            if let Some(n) = self.s.apps.iter().position(|v| v.key == a.key) {
                if self
                    .cards
                    .as_ref()
                    .is_some_and(|c| c.app.key == a.key && c.pinned)
                {
                    self.close_cards()
                } else {
                    self.cards(i, n, true)
                }
            } else {
                let mut menu = List::default();
                for w in &a.windows {
                    menu.add(&w.title, '\u{e737}', Choice::Switch(w.clone()))
                }
                self.popup(i, cursor(), menu, true, false);
            }
        } else if let Some(w) = a.windows.first() {
            self.close_all();
            if !self.smoke {
                shell::activate(w, toggle);
            }
        } else {
            self.start(a, &[])
        }
    }
    pub(super) fn arrange(&mut self) {
        if !self.trial && self.order.save(&self.dir).is_err() {
            self.warn("无法保存 Dock 排序。")
        }
        self.project();
    }
    fn open_url(&mut self, url: &str) {
        if self.smoke {
            return;
        }
        self.close_all();
        if !open(self.owner.0, url) && url == "ms-availablenetworks:" {
            open(self.owner.0, "ms-settings:network-wifi");
        }
    }
    pub(super) fn choice(&mut self, choice: Choice) {
        let Some(menu) = &mut self.menu else { return };
        if let Choice::Mute(n) | Choice::Mix(n) = choice {
            menu.adjust(n, 0);
            return;
        }
        let (i, p) = (menu.view, menu.anchor);
        self.menu = None;
        self.ignore_click_until = now() + 300;
        if self.views[i].scene.blocked {
            return;
        }
        match choice {
            Choice::Run(cmd) => self.action(i, cmd, p),
            Choice::Power(power) => {
                if self.trial {
                    self.warn("独立试用不会执行电源操作。")
                } else {
                    self.close_all();
                    power.execute(self.owner.0)
                }
            }
            Choice::Link(url) => self.open_url(url),
            Choice::Pair => {
                if !self.smoke {
                    let mut dir = [0u16; 1024];
                    unsafe {
                        windows_sys::Win32::System::SystemInformation::GetSystemDirectoryW(
                            dir.as_mut_ptr(),
                            1024,
                        );
                    }
                    let wizard = PathBuf::from(string(&dir)).join("DevicePairingWizard.exe");
                    if !wizard.is_absolute() || !wizard.is_file() || !open(self.owner.0, wizard) {
                        self.open_url("ms-settings:bluetooth")
                    }
                }
            }
            Choice::Output(id) => {
                if self.trial {
                    self.warn("独立试用不会改变默认输出设备。")
                } else {
                    self.bus.work(move || Notice::Output(audio::select(&id)))
                }
            }
            Choice::Slot(n) => self.popup(i, p, List::edit(&self.s.tiles, Some(n)), false, true),
            Choice::Assign(n, tile) => {
                Tile::replace(&mut self.s.tiles, n, tile);
                self.save_tiles()
            }
            Choice::Defaults => {
                self.s.tiles = Tile::DEFAULT;
                self.save_tiles()
            }
            Choice::Start(a) => self.start(&a, &[]),
            Choice::Select(a) => self.select(i, &a, false),
            Choice::Switch(w) => {
                self.close_all();
                if !self.smoke {
                    shell::activate(&w, false);
                }
            }
            Choice::Close(a) => {
                if !self.trial
                    && self.s.apps.iter().any(|current| {
                        a.can_still_close(current)
                            || current.members.iter().any(|m| a.can_still_close(m))
                    })
                {
                    for w in &a.windows {
                        shell::close(w);
                    }
                } else if self.trial {
                    self.warn("独立试用不会关闭其他应用的窗口。")
                }
            }
            Choice::Pin(a) => {
                if self.trial {
                    self.warn("独立试用不会写入 Dock 固定项。")
                } else if self.current(&a) {
                    if shell::toggle_pin(&self.dir, &a).is_err() {
                        self.warn("未能更改此固定项，请刷新应用后重试。")
                    }
                    self.notice_feed(events::PINS)
                }
            }
            Choice::Cards(key) => {
                if let Some(n) = self.s.apps.iter().position(|a| a.key == key) {
                    self.cards(i, n, true)
                }
            }
            Choice::Split(id) => {
                self.order.split(&id);
                self.arrange()
            }
            Choice::Reset => {
                self.order = Order::default();
                self.arrange()
            }
            Choice::Shell(a) => {
                if self.current(&a) {
                    self.native(i, &a, p)
                }
            }
            Choice::Recent(a, path) => {
                if shell::local_doc(&path) {
                    self.start(&a, &[PathBuf::from(path)])
                }
            }
            Choice::Refresh => self.refresh(),
            Choice::Unhide => {
                if !self.trial {
                    if config::save(
                        &self.dir.join("DockPins/hidden.json"),
                        &Vec::<String>::new(),
                        131072,
                    )
                    .is_err()
                    {
                        self.warn("无法恢复系统固定项。")
                    }
                    self.notice_feed(events::PINS)
                }
            }
            Choice::Tray(id, btn) => self.tray_action(i, &id, btn, p, false),
            Choice::TrayPin(key) => self.pin_tray(key.as_deref()),
            Choice::Rescan => {
                if let Some(t) = &self.tray {
                    t.request();
                    self.due.tray = now() + 150
                }
            }
            Choice::Mix(_) | Choice::Mute(_) => (),
        }
    }
    pub(super) fn pin_tray(&mut self, key: Option<&str>) {
        if let Some(t) = &mut self.tray {
            if !t.pin(key) {
                self.warn("未能更改固定项。顶栏最多可固定 3 个图标。")
            }
            self.rescan_tray()
        }
    }
    fn save_tiles(&mut self) {
        if !self.trial && config::save(&self.dir.join("quick.json"), &self.s.tiles, 2048).is_err() {
            self.warn("未能保存快捷按钮布局。")
        }
        self.mark(PANEL)
    }
    pub(super) fn refresh(&mut self) {
        self.notice_feed(events::ALL);
        self.refresh_status(true);
        self.due.visibility = 0;
        self.due.edges = 0;
        self.wallpaper();
        self.mark(ALL)
    }
}

impl Cove {
    fn changed(&mut self, old: Options, i: usize) {
        let next = &self.s.options;
        let rebuild =
            old.desktop != next.desktop || next.desktop && old.all_screens != next.all_screens;
        let taskbar = rebuild || old.hide_taskbar != next.hide_taskbar;
        let update = old.auto_check_updates != next.auto_check_updates;
        if taskbar && (self.lease.running() || self.lease.lost()) && !self.release() {
            self.allow_lease = false;
            self.warn("Windows 任务栏恢复未完成。")
        }
        if rebuild {
            if self.rebuild().is_err() {
                self.s.options = old;
                if self.rebuild().is_err() {
                    self.running = false;
                    self.exit_code = 1
                }
                self.warn("无法切换显示模式。");
                return;
            }
            self.reveal(i.min(self.views.len() - 1), Pane::Desktop, false);
        } else {
            self.sync_mouse();
            self.edges(false);
            for v in &mut self.views {
                v.scene.dock.layout(self.s.apps.len(), &self.s.options);
                if !self.s.options.zoom {
                    v.scene.dock.leave()
                }
                if !self.s.options.animate {
                    v.scene.advance(0., &self.s.options)
                }
                v.dirty = ALL;
                v.zones(&self.s);
            }
        }
        if taskbar {
            self.due.taskbar = now() + 100
        }
        if update {
            if self.s.options.auto_check_updates {
                self.check()
            } else {
                self.due.update = NEVER
            }
        }
        self.save();
        self.due.pointer = 0;
        self.due.frame = 0;
    }
    fn toggle(&mut self, i: usize, setting: Switch) {
        if self.trial
            && matches!(
                setting,
                Switch::Desktop | Switch::Startup | Switch::HideTaskbar
            )
        {
            self.warn("独立试用不接管桌面、系统任务栏或启动项。请先退出原版，再正常启动 Rust 版。");
            return;
        }
        let old = self.s.options.clone();
        let opt = &mut self.s.options;
        match setting {
            Switch::Zoom => opt.zoom = !opt.zoom,
            Switch::Animate => opt.animate = !opt.animate,
            Switch::MenuBar => opt.menu_bar = !opt.menu_bar,
            Switch::Desktop => opt.desktop = !opt.desktop,
            Switch::AutoHide => opt.dock_auto_hide = !opt.dock_auto_hide,
            Switch::AllScreens => opt.all_screens = !opt.all_screens,
            Switch::Startup => {
                if shell::set_startup(!opt.start_on_login).is_err() {
                    self.warn("未能更改登录启动，请检查 Windows 启动设置以及其他 Cove 副本。");
                    return;
                }
                opt.start_on_login = shell::startup(false);
            }
            Switch::HideTaskbar => opt.hide_taskbar = !opt.hide_taskbar,
            Switch::ShowDesktop => opt.click_to_show_desktop = !opt.click_to_show_desktop,
            Switch::HotCorner => opt.task_view_hot_corner = !opt.task_view_hot_corner,
            Switch::AutoCheck => opt.auto_check_updates = !opt.auto_check_updates,
        }
        self.changed(old, i)
    }
    fn volume(&mut self, n: Option<u8>) {
        if !self.trial {
            if audio::change(n).is_err() {
                self.refresh_status(true);
                return;
            }
            self.refresh_status(false)
        }
        if let Some(n) = n {
            self.s.status.volume = Some(n);
            if n > 0 {
                self.s.status.muted = false
            }
        } else {
            self.s.status.muted = !self.s.status.muted
        }
        self.mark(PANEL | HEADER)
    }
    fn brightness(&mut self, i: usize, n: u8) {
        let id = self.next();
        let v = &mut self.views[i];
        if v.scene.brightness.is_none() {
            return;
        }
        v.light_id = id;
        v.scene.brightness = Some(n);
        v.dirty |= PANEL;
        if !self.trial
            && let (Some(l), Some(work)) = (&v.light, &self.services)
        {
            work.light.write(l, n, id)
        }
    }
    pub(super) fn slider(&mut self, i: usize, action: Action, p: POINT) {
        let v = &self.views[i];
        let offset = v.point(p).x - v.scene.panel_rect(&self.s).x;
        let n = (((offset - 94.) / 156.) * 100.).round().clamp(0., 100.) as u8;
        match action {
            Action::VolumeSlider if self.s.status.volume != Some(n) => self.volume(Some(n)),
            Action::BrightnessSlider if v.scene.brightness != Some(n) => self.brightness(i, n),
            _ => (),
        }
    }
    pub(super) fn action(&mut self, i: usize, action: Action, p: POINT) {
        if i >= self.views.len() || self.views[i].scene.blocked {
            return;
        }
        let old = self.s.options.clone();
        match action {
            Action::None | Action::DockSpace => self.close(i),
            Action::Close => self.close(i),
            Action::Menu => self.header_menu(i),
            Action::Settings => {
                let page = self.views[i].scene.last_settings;
                self.reveal(i, page, true)
            }
            Action::StartMenu => self.start_menu(i),
            Action::Bin => self.open_url("shell:RecycleBinFolder"),
            Action::Pane(pane) => self.reveal(i, pane, true),
            Action::Tab(pane) => {
                let v = &mut self.views[i];
                v.scene.pane = pane;
                v.scene.last_settings = pane;
                v.scene.focused = Action::None;
                v.scene.panel_hits.clear();
                v.dirty |= PANEL;
            }
            Action::App(n) => {
                if let Some(a) = self.s.apps.get(n).cloned() {
                    self.select(i, &a, true)
                }
            }
            Action::Status(_) | Action::Media => {
                let same = self.views[i].scene.selected == action;
                self.views[i].scene.selected = action;
                self.reveal(i, Pane::Controls, same)
            }
            Action::Transport(key) => {
                if let (Some(track), Some(services)) = (&self.s.track, &self.services)
                    && track.enabled(key)
                    && !self.trial
                {
                    services.media.send(key, track.revision)
                }
            }
            Action::Tray(n) => {
                if let Some(item) = self.s.tray.get(n) {
                    self.tray_action(i, &item.key.clone(), tray::Button::Left, p, true)
                }
            }
            Action::Pin(n) => {
                if let Some(item) = self.s.tray.get(n) {
                    self.pin_tray(Some(&item.key.clone()))
                }
            }
            Action::Page(delta) => {
                let v = &mut self.views[i];
                v.scene.page = (v.scene.page as i32 + delta as i32)
                    .clamp(0, v.scene.pages(&self.s) as i32 - 1)
                    as usize;
                v.scene.focused = Action::None;
                v.scene.panel_hits.clear();
                v.dirty |= PANEL;
            }
            Action::Finish(n) => {
                self.s.options.material = n;
                self.changed(old, i)
            }
            Action::Size(n) => {
                self.s.options.size_mode = n;
                self.changed(old, i)
            }
            Action::Toggle(s) => self.toggle(i, s),
            Action::Choose => {
                if !self.smoke
                    && let Ok(path) = choose(self.views[i].main())
                {
                    self.pending_wallpaper = Some(path);
                    self.wallpaper()
                }
            }
            Action::Follow => {
                self.pending_wallpaper = None;
                self.s.options.wallpaper_path = None;
                self.save();
                self.wallpaper()
            }
            Action::Background => self.open_url("ms-settings:personalization-background"),
            Action::Exit => self.running = false,
            Action::Check => {
                self.reveal(i, Pane::Updates, false);
                self.check()
            }
            Action::Release => self.open_url(&release::page(&self.s.release)),
            Action::Tile(Tile::Network) => self.popup(i, p, List::network(), false, false),
            Action::Tile(Tile::Bluetooth) => {
                self.popup(i, p, List::bluetooth(&self.bluetooth), false, false)
            }
            Action::Tile(tile) => self.open_url(tile.spec().2),
            Action::Edit => self.popup(i, p, List::edit(&self.s.tiles, None), false, false),
            Action::Output => self.popup(i, p, List::outputs(&self.outputs), false, false),
            Action::Mixer => {
                if self.trial {
                    self.warn("独立试用不会更改应用音量。")
                } else {
                    self.popup(i, p, List::mixers(), false, false)
                }
            }
            Action::Volume(delta) => {
                if let Some(n) = self.s.status.volume {
                    self.volume(Some((n as i32 + delta as i32).clamp(0, 100) as u8))
                }
            }
            Action::Mute => self.volume(None),
            Action::Brightness(delta) => {
                if let Some(n) = self.views[i].scene.brightness {
                    self.brightness(i, (n as i32 + delta as i32).clamp(0, 100) as u8)
                }
            }
            Action::VolumeSlider | Action::BrightnessSlider => self.slider(i, action, p),
        }
    }
}
