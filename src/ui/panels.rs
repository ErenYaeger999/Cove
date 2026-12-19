use super::bars::{app_art, battery, network, settings, speaker, transport};
use super::*;

struct Panel<'a> {
    c: &'a Canvas,
    s: &'a Shared,
    scene: &'a mut Scene,
    area: Rect,
}
impl Scene {
    pub(super) fn panel(&mut self, c: &Canvas, s: &Shared, blur: bool) {
        let area = self.panel_rect(s);
        c.fade(self.reveal.value);
        self.glass.plate(
            c,
            area,
            self.material(s, self.anchor_panel(self.pane, s), glass::Kind::Panel, blur),
        );
        if self.reveal.value == 1. && s.options.animate && s.options.finish() == Finish::Liquid {
            glass::glint(c, area, 28., self.pointer);
        }
        let mut p = Panel {
            c,
            s,
            scene: self,
            area,
        };
        p.draw();
        if self.reveal.value == 1.
            && self.focused != Action::None
            && let Some((r, _)) = self.panel_hits.iter().find(|(_, a)| *a == self.focused)
        {
            c.border(r.inset(1.), 9., 1.7, BLUE)
        }
        c.fade(1.);
    }
}
impl Panel<'_> {
    fn r(&self, x: f32, y: f32, w: f32, h: f32) -> Rect {
        rect(x + self.area.x, y + self.area.y, w, h)
    }
    fn text(&self, (x, y, w): (f32, f32, f32), t: &str, size: f32, color: Color, bold: bool) {
        self.c.text(
            t,
            self.r(x, y - 13., w, 26.),
            size,
            if bold { Face::Bold } else { Face::Regular },
            Align::Left,
            color,
        )
    }
    fn note(&self, y: f32, t: &str) {
        self.text((24., y, 316.), t, 12.7, MUTED, false)
    }
    fn add(&mut self, r: Rect, a: Action) {
        self.scene.panel_hits.push((r, a))
    }
    fn hover(&self, a: Action) -> bool {
        self.scene.hover == a
    }
    fn capsule(&self, r: Rect, radius: f32, highlight: bool) {
        glass::inset(
            self.c,
            r,
            radius,
            self.s.options.finish() == Finish::Liquid,
            highlight,
        )
    }
    fn button(&mut self, r: Rect, label: &str, a: Action, primary: bool) {
        if primary {
            self.c.vertical(
                r,
                14.,
                if self.hover(a) {
                    0xff3283ff
                } else {
                    0xff216cef
                },
                0xff1156d3,
            );
        } else {
            self.capsule(r, 14., self.hover(a));
        }
        self.c.text(
            label,
            r,
            14.,
            Face::Bold,
            Align::Center,
            if primary { WHITE } else { INK },
        );
        self.add(r, a)
    }
    fn toggle(&mut self, y: f32, title: &str, on: bool, switch: Switch) {
        let cmd = Action::Toggle(switch);
        let r = self.r(18., y - 19., 326., 38.);
        if self.hover(cmd) {
            self.c.fill(r, 12., alpha(WHITE, 72))
        }
        self.text((24., y, 257.), title, 14.7, INK, false);
        let track = self.r(296., y - 11., 41., 22.);
        self.c
            .fill(track, 11., if on { BLUE } else { alpha(INK, 71) });
        self.c.border(track.inset(0.45), 10.5, 0.9, alpha(INK, 31));
        let knob = self.r(if on { 317. } else { 298. }, y - 9., 18., 18.);
        self.c.fill(knob.offset(0., 1.), 9., alpha(INK, 61));
        self.c.vertical(knob, 9., WHITE, 0xffebf3ff);
        self.add(r, cmd)
    }
    fn segment(&mut self, y: f32, labels: [&str; 3], choice: i32, action: fn(i32) -> Action) {
        let r = self.r(22., y, 318., 39.);
        self.c.fill(r, 14., alpha(0xff304562, 29));
        self.c.border(r.inset(0.45), 13.5, 0.9, alpha(INK, 32));
        for (i, label) in labels.into_iter().enumerate() {
            let a = action(i as i32);
            let cell = self.r(25. + i as f32 * 104., y + 3., 104., 33.);
            let chosen = choice == i as i32;
            if chosen {
                self.c.fill(cell.offset(0., 1.), 11., alpha(INK, 40));
                self.c
                    .vertical(cell, 11., alpha(WHITE, 251), alpha(0xffedf4ff, 237));
                self.c.border(cell.inset(0.5), 10.5, 0.9, alpha(WHITE, 198));
            } else if self.hover(a) {
                self.c.fill(cell, 11., alpha(WHITE, 65));
            }
            self.c.text(
                label,
                cell,
                14.,
                if chosen { Face::Bold } else { Face::Regular },
                Align::Center,
                if chosen { BLUE } else { INK },
            );
            self.add(cell, a);
        }
    }
    fn draw(&mut self) {
        let pane = self.scene.pane;
        if pane.settings() {
            settings(self.c, self.r(22., 18., 32., 32.));
            self.text((62., 34., 214.), "桌面设置", 19., INK, true);
            self.c
                .fill(self.r(22., 100.5, 318., 1.), 0., alpha(INK, 34));
            for (i, (page, title)) in [
                (Pane::Appearance, "外观"),
                (Pane::Desktop, "桌面"),
                (Pane::Wallpaper, "壁纸"),
                (Pane::Gestures, "手势"),
                (Pane::Updates, "更新"),
            ]
            .into_iter()
            .enumerate()
            {
                let r = self.r(22. + i as f32 * 63.6, 60., 63.6, 41.);
                let selected = pane == page;
                let a = Action::Tab(page);
                if self.hover(a) {
                    self.c.fill(r.inset(3.), 10., alpha(WHITE, 58))
                }
                self.c.text(
                    title,
                    r,
                    15.,
                    if selected { Face::Bold } else { Face::Regular },
                    Align::Center,
                    if selected { BLUE } else { MUTED },
                );
                if selected {
                    self.c
                        .fill(self.r(31.8 + i as f32 * 63.6, 98., 44., 3.), 1.5, BLUE)
                }
                self.add(r, a)
            }
            if self.s.has_update() && pane != Pane::Updates {
                self.c.dot(self.area.x + 331., self.area.y + 70., 3.5, BLUE)
            }
        } else {
            let title = match pane {
                Pane::More => "更多应用",
                Pane::Controls => "快捷设置",
                Pane::Tray => "后台应用",
                Pane::Calendar => &format!("{} 年 {} 月", self.s.date.year, self.s.date.month),
                _ => "Cove",
            };
            self.text((23., 35., 210.), title, 20., INK, true);
        }
        let close = self.r(311., 20., 29., 29.);
        self.capsule(close, 14.5, self.hover(Action::Close));
        self.c
            .symbol('\u{e711}', close.mid().x, close.mid().y, 12., MUTED);
        let opt = &self.s.options;
        match pane {
            Pane::Appearance => {
                self.text((24., 124., 290.), "玻璃材质", 14., MUTED, true);
                self.segment(139., ["液态", "磨砂", "纯色"], opt.material, Action::Finish);
                self.text((24., 198., 290.), "图标间距与大小", 14., MUTED, true);
                self.segment(213., ["紧凑", "标准", "舒展"], opt.size_mode, Action::Size);
                self.toggle(281., "悬停放大", opt.zoom, Switch::Zoom);
                self.toggle(323., "过渡动画", opt.animate, Switch::Animate);
                self.toggle(365., "显示顶部状态栏", opt.menu_bar, Switch::MenuBar);
            }
            Pane::Desktop => {
                self.toggle(131., "独立桌面模式", opt.desktop, Switch::Desktop);
                self.toggle(174., "自动隐藏 Dock", opt.dock_auto_hide, Switch::AutoHide);
                self.text(
                    (146., 174., 143.),
                    if opt.dock_auto_hide {
                        "鼠标移至底边唤出"
                    } else {
                        "保持常显"
                    },
                    12.,
                    MUTED,
                    false,
                );
                self.toggle(
                    217.,
                    "在所有显示器上显示",
                    opt.all_screens,
                    Switch::AllScreens,
                );
                self.toggle(260., "登录后启动 Cove", opt.start_on_login, Switch::Startup);
                self.toggle(
                    303.,
                    "隐藏 Windows 任务栏",
                    opt.hide_taskbar,
                    Switch::HideTaskbar,
                );
                self.note(
                    335.,
                    if opt.desktop {
                        "全屏时隐藏上下栏，退出时恢复任务栏"
                    } else {
                        "自动隐藏和任务栏选项在桌面模式下生效"
                    },
                );
                self.button(
                    self.r(22., 351., 318., 34.),
                    "退出 Cove",
                    Action::Exit,
                    false,
                );
            }
            Pane::Wallpaper => {
                let r = self.r(22., 119., 318., 136.);
                let wall = &self.scene.wall;
                let k = (r.w / wall.width as f32).max(r.h / wall.height as f32);
                let (w, h) = (wall.width as f32 * k, wall.height as f32 * k);
                self.c.push_clip(r);
                self.c
                    .image(wall, rect(r.mid().x - w / 2., r.mid().y - h / 2., w, h), 1.);
                self.c.pop_clip();
                self.c.border(r, 0., 1., alpha(WHITE, 162));
                self.note(
                    275.,
                    if self.scene.fallback {
                        "图片不可用，暂用默认背景"
                    } else if opt.wallpaper_path.is_none() {
                        "跟随系统壁纸"
                    } else {
                        "仅用于 Cove 外观，不更改系统壁纸"
                    },
                );
                self.button(
                    self.r(22., 294., 154., 40.),
                    "选择图片…",
                    Action::Choose,
                    true,
                );
                self.button(
                    self.r(186., 294., 154., 40.),
                    "跟随系统壁纸",
                    Action::Follow,
                    false,
                );
                self.button(
                    self.r(22., 344., 318., 38.),
                    "Windows 背景设置   ↗",
                    Action::Background,
                    false,
                );
            }
            Pane::Gestures => {
                self.toggle(
                    138.,
                    "点击空白处显示桌面",
                    opt.click_to_show_desktop,
                    Switch::ShowDesktop,
                );
                self.note(169., "点桌面空白处收起所有窗口，再点一次还原。");
                self.note(191., "点击图标或拖动框选时不会触发。");
                self.c
                    .fill(self.r(22., 218., 318., 1.), 0.5, alpha(INK, 34));
                self.toggle(
                    251.,
                    "右上角打开任务视图",
                    opt.task_view_hot_corner,
                    Switch::HotCorner,
                );
                self.note(282., "在屏幕右上角停留约 0.3 秒，预览打开的窗口。");
                self.note(304., "全屏或拖动时暂停，移开后可再次触发。");
                let r = self.r(22., 342., 318., 39.);
                self.capsule(r, 14., false);
                self.c.center(
                    if opt.desktop {
                        "手势适用于显示 Cove 的屏幕"
                    } else {
                        "切换至独立桌面模式后，手势才会生效"
                    },
                    r,
                    12.5,
                    MUTED,
                );
            }
            Pane::Updates => self.updates(),
            Pane::Controls => self.controls(),
            Pane::Tray | Pane::More => self.grid(pane == Pane::Tray),
            Pane::Calendar => self.calendar(),
            Pane::About => {
                self.note(
                    78.,
                    concat!("Windows 11 桌面    /    ", env!("CARGO_PKG_VERSION")),
                );
                self.note(111., "右键 Dock 设置图标可管理任务栏或退出。");
                self.note(153., "F2    桌面设置            F3    快捷设置");
                self.note(186., "F5    刷新应用            Ctrl + O    选择壁纸");
                self.note(219., "Esc   收起面板");
                self.button(
                    self.r(22., 251., 151., 38.),
                    "检查更新",
                    Action::Check,
                    false,
                );
                self.button(
                    self.r(183., 251., 157., 38.),
                    "打开桌面设置",
                    Action::Settings,
                    true,
                );
            }
            _ => (),
        }
        self.add(self.r(307., 16., 38., 38.), Action::Close)
    }
    fn updates(&mut self) {
        let (glyph, title, tint) = match &self.s.release {
            Release::Current => ('\u{e73e}', "已是最新版本".into(), 0xff12845d),
            Release::Available(version) => ('\u{e896}', format!("发现新版 {version}"), BLUE),
            Release::Checking => ('\u{e895}', "正在检查更新…".into(), BLUE),
            Release::Failed => ('\u{e7ba}', "暂时无法检查更新".into(), 0xffb75708),
            Release::Idle => ('\u{e895}', "Cove 软件更新".into(), BLUE),
        };
        self.capsule(self.r(22., 120., 318., 86.), 18., false);
        self.c.fill(self.r(36., 140., 46., 46.), 15., tint);
        self.c
            .symbol(glyph, self.area.x + 59., self.area.y + 163., 23., WHITE);
        self.text((95., 151., 234.), &title, 16., INK, true);
        self.text(
            (95., 176., 234.),
            concat!("当前版本  ", env!("CARGO_PKG_VERSION")),
            12.5,
            MUTED,
            false,
        );
        self.toggle(
            239.,
            "自动检查更新",
            self.s.options.auto_check_updates,
            Switch::AutoCheck,
        );
        self.note(267., "启动后及每 24 小时查询一次 GitHub。");
        self.note(287., "包含正式版和预览版，不会自动下载或安装。");
        let detail = if self.s.release == Release::Failed {
            "请检查网络连接，或稍后重试".into()
        } else if !self.s.checked.is_empty() {
            format!("上次检查  {}", self.s.checked)
        } else {
            "尚未检查".into()
        };
        self.c
            .center(&detail, self.r(22., 309., 318., 26.), 12.5, MUTED);
        if self.s.has_update() {
            self.button(
                self.r(22., 343., 138., 40.),
                "重新检查",
                Action::Check,
                false,
            );
            self.button(
                self.r(170., 343., 170., 40.),
                "查看新版",
                Action::Release,
                true,
            );
        } else if self.s.release == Release::Checking {
            self.c
                .center("正在连接…", self.r(22., 343., 318., 40.), 14., BLUE)
        } else {
            self.button(
                self.r(22., 343., 318., 40.),
                "检查更新",
                Action::Check,
                true,
            );
        }
    }
    fn calendar(&self) {
        let date = self.s.date;
        for (i, ch) in "一二三四五六日".chars().enumerate() {
            self.c.center(
                &ch.to_string(),
                self.r(22. + i as f32 * 46., 67., 42., 30.),
                14.,
                MUTED,
            )
        }
        let first = (date.weekday as usize + 35 - date.day as usize) % 7;
        for day in 1..=date.days() {
            let i = first + day - 1;
            let r = self.r(
                27. + (i % 7) as f32 * 46.,
                104. + (i / 7) as f32 * 38.,
                32.,
                32.,
            );
            let today = day == date.day as usize;
            if today {
                self.c.fill(r, 16., BLUE)
            }
            self.c.text(
                &day.to_string(),
                r,
                14.,
                if today { Face::Bold } else { Face::Regular },
                Align::Center,
                if today { WHITE } else { INK },
            );
        }
    }

    fn grid(&mut self, tray: bool) {
        let (s, c) = (self.s, self.c);
        let pages = self.scene.pages(s);
        let page = self.scene.page.min(pages - 1);
        let per = if tray { 16 } else { 8 };
        let start = if tray { 0 } else { self.scene.visible_apps(s) } + page * per;
        if tray {
            self.capsule(self.r(19., 58., 324., self.area.h - 102.), 19., false);
            if s.tray.is_empty() {
                c.center(
                    "等待应用注册托盘图标",
                    self.r(22., 77., 318., 30.),
                    14.,
                    MUTED,
                );
            }
        }
        for n in 0..per {
            let i = start + n;
            let x = 23. + (n % 4) as f32 * 80.;
            let y = 62. + (n / 4) as f32 * if tray { 70. } else { 105. };
            let r = self.r(x, y, 76., if tray { 66. } else { 101. });
            let a = if tray {
                Action::Tray(i)
            } else {
                Action::App(i)
            };
            if self.hover(a) {
                c.fill(r, 13., alpha(WHITE, 109))
            }
            if tray {
                let Some(item) = s.tray.get(i) else { break };
                c.image(&item.icon, self.r(x + 22., y + 8., 32., 32.), 1.);
                c.center(&item.label, self.r(x + 2., y + 42., 72., 20.), 11.5, INK);
                self.add(r, a);
                let pin = self.r(x + 54., y, 22., 23.);
                if item.pinned || self.hover(a) || self.hover(Action::Pin(i)) {
                    c.fill(pin, 11., if item.pinned { BLUE } else { alpha(WHITE, 167) });
                    c.symbol(
                        if item.pinned { '\u{e840}' } else { '\u{e718}' },
                        pin.mid().x,
                        pin.mid().y,
                        11.,
                        if item.pinned { WHITE } else { BLUE },
                    );
                }
                self.add(pin, Action::Pin(i));
            } else {
                let Some(app) = s.apps.get(i) else { break };
                app_art(c, s, app, self.r(x + 13., y + 11., 50., 50.));
                c.center(&app.name, self.r(x, y + 66., 76., 26.), 12., INK);
                if app.running() {
                    c.dot(r.mid().x, r.bottom() - 6., 2., INK)
                }
                self.add(r, a);
            }
        }
        let y = self.area.h - 38.;
        if pages > 1 {
            if page > 0 {
                self.button(self.r(22., y, 84., 30.), "上一页", Action::Page(-1), false)
            }
            if page + 1 < pages {
                self.button(self.r(256., y, 84., 30.), "下一页", Action::Page(1), false)
            }
            c.center(
                &format!("{} / {}", page + 1, pages),
                self.r(104., y, 154., 30.),
                13.,
                MUTED,
            );
        } else if tray {
            c.center(
                "拖动排序   ·   点击图钉固定到顶栏",
                self.r(20., y, 322., 29.),
                12.,
                MUTED,
            );
        }
    }
    fn card(&self, r: Rect, highlight: bool) {
        self.capsule(r, 18., highlight);
        if self.s.options.finish() == Finish::Liquid
            && self.s.options.animate
            && self.scene.reveal.value == 1.
        {
            glass::glint(self.c, r, 18., self.scene.pointer)
        }
    }
    fn pill(&mut self, x: f32, y: f32, label: &str, action: Action) {
        let area = self.r(x, y - 14., 60., 28.);
        self.capsule(area, 14., self.hover(action));
        self.c
            .text(label, area, 13., Face::Bold, Align::Center, BLUE);
        self.add(area, action)
    }
    fn slider(&mut self, y: f32, level: u8, volume: bool) {
        let c = self.c;
        for (x, change, glyph) in [(70., -5, '\u{e738}'), (274., 5, '\u{e710}')] {
            let a = if volume {
                Action::Volume(change)
            } else {
                Action::Brightness(change)
            };
            let button = self.r(x - 14., y - 17., 28., 34.);
            if self.hover(a) {
                c.fill(button, 12., alpha(WHITE, 110))
            }
            c.symbol(glyph, button.mid().x, button.mid().y, 12., BLUE);
            self.add(button, a)
        }
        let w = 156. * level as f32 / 100.;
        c.fill(self.r(94., y - 3., 156., 6.), 3., alpha(MUTED, 41));
        c.fill(
            self.r(94., y - 3., w, 6.),
            3.,
            if volume && self.s.status.muted {
                MUTED
            } else {
                BLUE
            },
        );
        let knob = self.r(94. + w - 7., y - 7., 14., 14.);
        c.fill(knob.inset(-1.8).offset(0., 0.6), 9., alpha(INK, 44));
        c.fill(knob, 7., WHITE);
        c.text(
            &format!("{level}%"),
            self.r(285., y - 14., 44., 28.),
            12.5,
            Face::Regular,
            Align::Right,
            INK,
        );
        self.add(
            self.r(86., y - 17., 172., 34.),
            if volume {
                Action::VolumeSlider
            } else {
                Action::BrightnessSlider
            },
        );
    }
    fn controls(&mut self) {
        let (s, c) = (self.s, self.c);
        let st = &s.status;
        self.pill(241., 34., "编辑", Action::Edit);
        for (i, tile) in s.tiles.into_iter().enumerate() {
            let (x, y) = (20. + 165. * (i % 2) as f32, 89.5 + 63. * (i / 2) as f32);
            let area = self.r(x, y - 27.5, 157., 55.);
            let a = Action::Tile(tile);
            let selected = self.scene.selected == Action::Status(tile);
            self.card(area, selected || self.hover(a));
            let (label, glyph, _) = tile.spec();
            let detail = match tile {
                Tile::Network => if st.connected {
                    if st.wireless {
                        "Wi-Fi 已连接"
                    } else {
                        "有线连接"
                    }
                } else {
                    "未连接"
                }
                .into(),
                Tile::Bluetooth => {
                    if !st.device.is_empty() {
                        st.device.clone()
                    } else {
                        match st.bluetooth {
                            Some(true) => "已开启",
                            Some(false) => "已关闭",
                            None => "设备设置",
                        }
                        .into()
                    }
                }
                Tile::Power => st.battery.map_or_else(
                    || "电源与睡眠".into(),
                    |n| format!("{} {n}%", if st.charging { "充电中" } else { "剩余" }),
                ),
                Tile::Input => st.input.clone(),
                Tile::Sound => st.volume.map_or_else(
                    || "设备设置".into(),
                    |n| {
                        if st.muted {
                            "已静音".into()
                        } else {
                            format!("{n}%")
                        }
                    },
                ),
                _ => "打开设置".into(),
            };
            let active = selected
                || tile == Tile::Network && st.connected
                || tile == Tile::Bluetooth && st.bluetooth == Some(true);
            let ink = if active { WHITE } else { BLUE };
            let center = Point {
                x: area.x + 28.,
                y: area.mid().y,
            };
            c.dot(
                center.x,
                center.y,
                17.,
                if active { BLUE } else { alpha(0xffdbe8ff, 200) },
            );
            if tile == Tile::Power
                && let Some(n) = st.battery
            {
                battery(c, center, n, st.charging, ink)
            } else {
                c.symbol(
                    if tile == Tile::Network {
                        network(st)
                    } else {
                        glyph
                    },
                    center.x,
                    center.y,
                    17.,
                    ink,
                )
            }
            self.text((x + 53., y - 9., 86.), label, 13.5, INK, true);
            self.text((x + 53., y + 10., 84.), &detail, 12., MUTED, false);
            c.symbol('\u{e76c}', area.x + 143., center.y, 10., MUTED);
            self.add(area, a);
        }
        self.card(
            self.r(20., 188., 322., 84.),
            self.scene.selected == Action::Status(Tile::Sound),
        );
        let output = if !st.output.is_empty() {
            &st.output
        } else if st.volume.is_some() {
            "默认音频输出"
        } else {
            "无音频输出"
        };
        self.text((34., 210., 201.), output, 14., INK, true);
        c.symbol(
            '\u{e70d}',
            self.area.x + 248.,
            self.area.y + 211.,
            12.,
            MUTED,
        );
        self.add(self.r(27., 193., 231., 34.), Action::Output);
        self.pill(270., 210., "混音", Action::Mixer);
        c.symbol(
            speaker(st),
            self.area.x + 42.,
            self.area.y + 246.,
            20.,
            if st.muted { MUTED } else { BLUE },
        );
        if let Some(level) = st.volume {
            self.add(self.r(26., 229., 30., 34.), Action::Mute);
            self.slider(246., level, true);
        } else {
            self.text(
                (62., 246., 258.),
                "检查输出设备和声音设置",
                13.,
                BLUE,
                false,
            );
            self.add(self.r(26., 229., 310., 34.), Action::Tile(Tile::Sound));
        }
        let light = self.r(20., 280., 322., 57.);
        self.card(light, false);
        c.symbol('\u{e706}', self.area.x + 42., self.area.y + 308., 20., BLUE);
        if let Some(level) = self.scene.brightness {
            self.slider(308., level, false)
        } else {
            self.text((65., 308., 160.), "显示亮度", 14., INK, true);
            self.text((249., 308., 61.), "显示设置", 13., BLUE, false);
            c.symbol(
                '\u{e76c}',
                self.area.x + 317.,
                self.area.y + 308.,
                11.,
                BLUE,
            );
            self.add(light, Action::Tile(Tile::Display))
        }
        self.card(self.r(20., 345., 322., 81.), false);
        let badge = self.r(33., 364., 43., 43.);
        c.fill(badge, 13., alpha(WHITE, 115));
        c.symbol('\u{ec4f}', badge.mid().x, badge.mid().y, 21., BLUE);
        if let Some(t) = &s.track {
            self.text(
                (86., if t.artist.is_empty() { 385. } else { 376. }, 116.),
                &t.title,
                13.7,
                INK,
                true,
            );
            self.text((86., 396., 116.), &t.artist, 12.5, MUTED, false);
            for (i, key) in [Transport::Previous, Transport::Toggle, Transport::Next]
                .into_iter()
                .enumerate()
            {
                let button = self.r(204. + i as f32 * 42., 366., 40., 40.);
                let cmd = Action::Transport(key);
                let enabled = t.enabled(key);
                let (x, y) = (button.mid().x, button.mid().y);
                if key == Transport::Toggle {
                    c.dot(x, y, 18., alpha(BLUE, if enabled { 255 } else { 93 }))
                } else if self.hover(cmd) {
                    c.dot(x, y, 17., alpha(WHITE, 115))
                }
                transport(
                    c,
                    key,
                    x,
                    y,
                    t.playing,
                    if key == Transport::Toggle {
                        WHITE
                    } else if enabled {
                        INK
                    } else {
                        alpha(INK, 78)
                    },
                );
                if enabled {
                    self.add(button, cmd)
                }
            }
        } else {
            self.text((86., 385., 220.), "暂无播放内容", 14., MUTED, false);
        }
    }
}
