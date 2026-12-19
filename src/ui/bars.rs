use super::*;

fn sail(c: &Canvas, ink: Color) {
    c.polygon(
        &[
            (20., 21.),
            (24., 17.5),
            (27., 13.6),
            (29.3, 7.4),
            (29.3, 21.),
        ],
        ink,
    );
    c.polygon(&[(31., 12.), (31., 21.), (37.5, 21.)], ink);
    c.polygon(&[(19.5, 22.7), (39., 22.7), (35., 26.), (23.4, 26.)], ink);
}
pub(crate) fn settings(c: &Canvas, r: Rect) {
    let k = r.w / 49.;
    c.fill(r.offset(0., 1.2 * k), r.w * 0.225, alpha(INK, 68));
    c.gradient(
        r,
        r.w * 0.23,
        (r.x, r.y),
        (r.right(), r.bottom()),
        &[(0., 0xff43b9ff), (0.52, 0xff4465f6), (1., 0xff7025db)],
    );
    c.border(r.inset(0.42 * k), r.w * 0.22, 0.84 * k, alpha(WHITE, 143));
    for (y, x) in [(16., 14.5), (32., 32.)] {
        let yy = r.y + y * k;
        c.fill(
            rect(r.x + 8. * k, yy - 1.2 * k, 33. * k, 3.7 * k),
            1.8 * k,
            alpha(0xff18256a, 120),
        );
        c.fill(
            rect(r.x + 8. * k, yy - 1.8 * k, 33. * k, 3.5 * k),
            1.7 * k,
            alpha(WHITE, 181),
        );
        c.dot(r.x + x * k, yy + 1.2 * k, 6.3 * k, alpha(INK, 70));
        c.vertical(
            rect(r.x + (x - 6.) * k, yy - 6. * k, 12. * k, 12. * k),
            6. * k,
            WHITE,
            0xffe2efff,
        );
    }
}
pub(crate) fn windows_logo(c: &Canvas, r: Rect) {
    let t = r.inset(-r.w * 0.035);
    let w = t.w * 0.478;
    for i in 0..4 {
        let cell = rect(
            t.x + (i % 2) as f32 * (t.w - w),
            t.y + (i / 2) as f32 * (t.w - w),
            w,
            w,
        );
        c.fill(cell.offset(0., 1.2), w * 0.16, alpha(INK, 56));
        let (start, end) = [
            (0xff67eaff, 0xff0eaaef),
            (0xff13cafa, 0xff0481ed),
            (0xff19c7fb, 0xff0070ef),
            (0xff048dff, 0xff0d49cb),
        ][i];
        c.gradient(
            cell,
            w * 0.16,
            (cell.x, cell.y),
            (cell.right(), cell.bottom()),
            &[(0., start), (1., end)],
        );
        c.border(cell.inset(0.35), w * 0.15, 0.7, alpha(WHITE, 115));
    }
}
pub(crate) fn app_art(c: &Canvas, s: &Shared, app: &App, r: Rect) {
    if app.group() {
        glass::inset(c, r, r.w * 0.23, true, false);
        let side = r.w * 0.37;
        for (i, a) in app.members.iter().take(4).enumerate() {
            app_art(
                c,
                s,
                a,
                rect(
                    r.x + r.w * (0.092 + 0.446 * (i % 2) as f32),
                    r.y + r.h * (0.092 + 0.446 * (i / 2) as f32),
                    side,
                    side,
                ),
            );
        }
    } else if let Some(icon) = s.icons.get(&app.key) {
        c.image(icon, r, 1.);
    } else {
        c.vertical(r, r.w * 0.23, 0xff5178c1, 0xff345395);
        c.text(
            &app.name.chars().take(1).collect::<String>(),
            r,
            r.w * 0.52,
            Face::Bold,
            Align::Center,
            WHITE,
        );
    }
}
pub(super) fn transport(c: &Canvas, key: Transport, x: f32, y: f32, playing: bool, color: Color) {
    if key == Transport::Toggle && playing {
        c.fill(rect(x - 5.2, y - 6., 3.8, 12.), 0.95, color);
        c.fill(rect(x + 1.4, y - 6., 3.8, 12.), 0.95, color);
    } else {
        let d = if key == Transport::Previous { -1. } else { 1. };
        let x = if key == Transport::Toggle {
            x + 1.
        } else {
            x - d * 1.5
        };
        c.polygon(
            &[
                (x - 4.7 * d, y - 5.9),
                (x + 4.9 * d, y),
                (x - 4.7 * d, y + 5.9),
            ],
            color,
        );
        if key != Transport::Toggle {
            c.fill(rect(x + 5.2 * d - 0.85, y - 5.9, 1.7, 11.8), 0.8, color);
        }
    }
}
pub(super) fn battery(c: &Canvas, p: Point, n: u8, charging: bool, ink: Color) {
    c.border(rect(p.x - 11., p.y - 5., 21., 10.), 2.5, 1.5, ink);
    c.fill(rect(p.x + 11.7, p.y - 2.1, 1.9, 4.2), 0.95, ink);
    if n > 0 {
        c.fill(
            rect(p.x - 9., p.y - 3., (17. * n as f32 / 100.).max(1.), 6.),
            1.,
            if charging {
                0xff19ba6a
            } else if n < 15 {
                0xffec545a
            } else {
                ink
            },
        )
    }
}
pub(super) fn speaker(s: &Status) -> char {
    if s.muted || s.volume == Some(0) {
        '\u{e74f}'
    } else if s.volume.is_some_and(|n| n < 36) {
        '\u{e993}'
    } else {
        '\u{e995}'
    }
}
pub(super) fn network(s: &Status) -> char {
    if !s.connected {
        '\u{f384}'
    } else if s.wireless {
        '\u{e701}'
    } else {
        '\u{e839}'
    }
}

impl Scene {
    fn capsule(&mut self, c: &Canvas, t: &Track, right: f32, ink: Color) {
        let w = (self.dock.width - 650.).clamp(244., 326.).min(right - 116.);
        if w < 158. {
            return;
        }
        let x = right - w;
        let shell = rect(x, 3.5, w, 28.);
        let face = if self.light_right {
            alpha(WHITE, 150)
        } else {
            alpha(0xff131c30, 180)
        };
        let accent = if self.light_right { BLUE } else { 0xff9cd2ff };
        c.fill(shell, 14., face);
        c.border(shell, 14., 0.8, alpha(ink, 29));
        let keys = right - 107.;
        let hit = rect(x, 0., keys - x, 35.);
        self.header_hits.push((hit, Action::Media));
        if self.hover == Action::Media
            || self.pane == Pane::Controls && self.selected == Action::Media
        {
            c.fill(rect(x, 3.5, keys - x, 28.), 14., alpha(accent, 26));
        }
        for (i, h) in [4., 10., 15., 9., 4.].into_iter().enumerate() {
            let h = if t.playing { h } else { 3. };
            c.fill(
                rect(x + 12. + i as f32 * 3.6, 17.5 - h * 0.5, 1.95, h),
                1.,
                accent,
            );
        }
        let max_width = keys - x - 44.;
        let width = c.measure(&t.title, 13., Face::Bold);
        c.bold(&t.title, rect(x + 35., 2., max_width, 30.), 13., ink);
        if !t.artist.is_empty() && width + 42. < max_width {
            c.label(
                &format!("·  {}", t.artist),
                rect(x + 42. + width, 2.5, max_width - width - 7., 30.),
                12.5,
                alpha(ink, 173),
            );
        }
        c.line(keys - 3., 10., keys - 3., 25., 0.75, alpha(ink, 42));
        for (i, key) in [Transport::Previous, Transport::Toggle, Transport::Next]
            .into_iter()
            .enumerate()
        {
            let r = rect(keys + 34. * i as f32, 0., 34., 35.);
            let a = Action::Transport(key);
            if t.enabled(key) {
                self.header_hits.push((r, a));
                if self.hover == a {
                    c.fill(r.inset(4.), 13., alpha(ink, 30));
                }
            }
            transport(
                c,
                key,
                r.mid().x,
                17.5,
                t.playing,
                if t.enabled(key) { ink } else { alpha(ink, 71) },
            );
        }
    }

    pub(super) fn header(&mut self, c: &Canvas, s: &Shared) {
        let w = self.dock.width;
        let tint = |light: bool| {
            if light {
                alpha(0xfffbfbff, if s.options.desktop { 185 } else { 102 })
            } else {
                alpha(0xff0a1128, if s.options.desktop { 175 } else { 100 })
            }
        };
        let (l, r) = (tint(self.light_left), tint(self.light_right));
        c.gradient(
            rect(0., 0., w, 35.),
            0.,
            (0., 0.),
            (w, 0.),
            &[(0., l), (0.34, l), (0.66, r), (1., r)],
        );
        let (left, ink) = (
            if self.light_left { INK } else { WHITE },
            if self.light_right { INK } else { WHITE },
        );
        self.header_hits
            .push((rect(12., 0., 92., 35.), Action::Menu));
        if self.hover == Action::Menu {
            c.fill(rect(12., 3., 92., 29.), 8., alpha(left, 26))
        }
        sail(c, left);
        c.bold("Cove", rect(46., 0., 45., 34.5), 15., left);
        c.symbol('\u{e70d}', 95., 17.5, 9., left);
        for (i, tile) in [Tile::Input, Tile::Power, Tile::Sound, Tile::Network]
            .into_iter()
            .enumerate()
        {
            let hit = rect(w - 338. + 40. * i as f32, 0., 40., 35.);
            let p = hit.mid();
            let action = Action::Status(tile);
            self.header_hits.push((hit, action));
            if self.hover == action || self.pane == Pane::Controls && self.selected == action {
                c.fill(rect(hit.x + 1.5, 3., 37., 29.), 8., alpha(ink, 34))
            }
            match tile {
                Tile::Input => c.text(&s.status.input, hit, 13.5, Face::Bold, Align::Center, ink),
                Tile::Power => {
                    if let Some(n) = s.status.battery {
                        battery(c, p, n, s.status.charging, ink)
                    } else {
                        c.symbol('\u{e945}', p.x, p.y, 18., ink)
                    }
                }
                Tile::Sound => c.symbol(speaker(&s.status), p.x, p.y, 18.5, ink),
                _ => c.symbol(network(&s.status), p.x, p.y, 18., ink),
            }
        }
        let clock = rect(w - 178., 0., 174., 35.);
        let a = Action::Pane(Pane::Calendar);
        self.header_hits.push((clock, a));
        if self.hover == a || self.pane == Pane::Calendar {
            c.fill(clock.inset(3.), 8., alpha(ink, 31))
        }
        c.text(
            &s.date.clock(),
            rect(w - 178., 0., 161., 34.),
            13.5,
            Face::Regular,
            Align::Right,
            ink,
        );
        let mut right = w - 338.;
        if s.tray_enabled {
            let pins = s
                .tray
                .iter()
                .enumerate()
                .filter(|(_, t)| t.pinned)
                .take(3)
                .collect::<Vec<_>>();
            right -= 4. + 30. * (1 + pins.len()) as f32;
            for i in 0..=pins.len() {
                let area = rect(right + 30. * i as f32, 0., 30., 35.);
                let a = if let Some((index, _)) = pins.get(i) {
                    Action::Tray(*index)
                } else {
                    Action::Pane(Pane::Tray)
                };
                self.header_hits.push((area, a));
                if self.hover == a || a == Action::Pane(Pane::Tray) && self.pane == Pane::Tray {
                    c.fill(area.inset(2.), 8., alpha(ink, 37))
                }
                if let Some((_, t)) = pins.get(i) {
                    c.image(&t.icon, rect(area.x + 5., 7.5, 20., 20.), 1.);
                } else {
                    c.symbol('\u{e70d}', area.mid().x, 17.5, 12., ink)
                }
            }
        }
        if let Some(track) = s.capsule() {
            self.capsule(c, track, right - 14., ink)
        }
    }

    pub(super) fn draw_dock(&mut self, c: &Canvas, s: &Shared, blur: bool) {
        let dock = self.dock;
        let k = dock.density;
        let delta = (dock.height - dock.plate().y + 80.) * (1. - dock.reveal.value);
        let r = dock.plate().offset(0., delta);
        self.glass
            .plate(c, r, self.material(s, r, glass::Kind::Dock, blur));
        if s.options.animate && s.options.finish() == Finish::Liquid {
            glass::glint(c, r, glass::radius(glass::Kind::Dock, r.h), self.pointer);
        }
        let cy = r.mid().y;
        for x in [
            dock.center(0) + 39. * k,
            dock.center(dock.count - 1) - 39. * k,
        ] {
            c.line(x, cy - 18. * k, x, cy + 18. * k, 1., alpha(0xff132449, 79));
            c.line(
                x + 0.9,
                cy - 18. * k,
                x + 0.9,
                cy + 18. * k,
                0.8,
                alpha(WHITE, 71),
            );
        }
        for i in 0..dock.count {
            let mut tile = dock.tile(i).offset(0., delta);
            let mid = tile.mid().x;
            let action = self.slot(i, s);
            let (mut running, mut active) = (false, false);
            let name = match action {
                Action::StartMenu => {
                    windows_logo(c, tile);
                    "开始菜单".to_string()
                }
                Action::Settings => {
                    settings(c, tile);
                    running = self.pane.settings();
                    if s.has_update() {
                        let x = tile.right() - tile.w * 0.08;
                        let y = tile.y + tile.w * 0.03;
                        c.dot(x, y, tile.w * 0.13, WHITE);
                        c.dot(x, y, tile.w * 0.105, BLUE);
                        "设置 · 有新版本"
                    } else {
                        "设置"
                    }
                    .to_owned()
                }
                Action::Bin => {
                    if let Some(img) = s.bins[s.bin_full as usize].as_ref() {
                        c.image(img, tile.inset(0.6 * k), 1.);
                    } else {
                        c.symbol(
                            if s.bin_full { '\u{e74d}' } else { '\u{ea99}' },
                            mid,
                            tile.mid().y,
                            tile.w * 0.8,
                            INK,
                        );
                    }
                    if s.bin_full {
                        "回收站 · 有文件"
                    } else {
                        "回收站 · 空"
                    }
                    .into()
                }
                Action::App(n) => {
                    let Some(app) = s.apps.get(n) else { continue };
                    if self.target == Some(n) {
                        c.fill(
                            tile.inset(-5.),
                            tile.w * 0.30,
                            if self.merging || self.drag.is_none() {
                                alpha(BLUE, 215)
                            } else {
                                alpha(WHITE, 161)
                            },
                        );
                    }
                    if self.drag == Some(n) {
                        tile = tile.inset(tile.w * 0.12)
                    }
                    app_art(c, s, app, tile);
                    running = app.running();
                    active = app.active();
                    if app.windows.iter().any(|w| w.alert && !w.active) {
                        let (x, y) = (tile.right() - tile.w * 0.07, tile.y);
                        c.dot(x, y, tile.w * 0.145, WHITE);
                        c.dot(x, y, tile.w * 0.119, 0xfff3394d);
                    }
                    if self.target == Some(n) {
                        if self.drag.is_none() {
                            format!("用 {} 打开", app.name)
                        } else if self.merging {
                            "松开以合并应用".into()
                        } else {
                            "松开以排序 · 停留以成组".into()
                        }
                    } else if app.group() {
                        format!("{} · {} 个应用", app.name, app.members.len())
                    } else if app.windows.len() > 1 {
                        format!("{} · {}", app.name, app.windows.len())
                    } else {
                        app.name.clone()
                    }
                }
                _ => {
                    running = self.pane == Pane::More;
                    c.fill(tile, tile.w * 0.24, alpha(0xff2e4160, 203));
                    for n in -1..=1 {
                        c.dot(
                            mid + tile.w * 0.21 * n as f32,
                            tile.mid().y,
                            tile.w * 0.058,
                            WHITE,
                        );
                    }
                    "更多应用".into()
                }
            };
            if running {
                let span = if active { 11. } else { 4. };
                let dot = rect(mid - span / 2., cy + 27. * k, span, 4.);
                c.fill(dot.inset(-0.65), 3., alpha(WHITE, 117));
                c.fill(dot, 2., alpha(INK, 225));
            }
            if self.focused == action && dock.keyboard {
                c.border(tile.inset(-3.), tile.w * 0.24, 1.6, BLUE)
            }
            if dock.hover == Some(i) && self.pane == Pane::None && self.preview.is_none() {
                let width = (c.measure(&name, 14., Face::Regular) + 25.)
                    .min(285.)
                    .min(dock.width - 16.);
                let x = (mid - width * 0.5).clamp(8., dock.width - width - 8.);
                let y = r.y - 48. - k * dock.strength.value * 13.;
                let bubble = rect(x, y, width, 32.);
                c.fill(bubble, 13., alpha(0xff151d35, 229));
                c.center(&name, bubble.inset(5.), 14., WHITE);
            }
        }
    }
}
