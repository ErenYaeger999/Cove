//! Non-modal menus retain focus and scrolling but never stop fullscreen detection.
use super::*;
use power::Power;
#[derive(Clone)]
pub enum Choice {
    Run(Action),
    Power(Power),
    Link(&'static str),
    Pair,
    Output(String),
    Slot(usize),
    Assign(usize, Tile),
    Defaults,
    Start(App),
    Select(App),
    Switch(Window),
    Close(App),
    Pin(App),
    Cards(String),
    Split(String),
    Reset,
    Shell(App),
    Recent(App, String),
    Refresh,
    Unhide,
    Tray(String, tray::Button),
    TrayPin(Option<String>),
    Rescan,
    Mix(usize),
    Mute(usize),
}
struct Row {
    label: String,
    icon: char,
    choice: Option<Choice>,
    picture: Option<Image>,
    rule: bool,
}
impl Row {
    fn height(&self) -> f32 {
        if self.rule {
            9.
        } else if self.choice.is_none() && self.icon == '\0' {
            28.
        } else if matches!(self.choice, Some(Choice::Mix(_))) {
            42.
        } else {
            35.
        }
    }
}
#[derive(Default)]
pub struct List {
    rows: Vec<Row>,
    mixers: Vec<audio::Mixer>,
}
impl List {
    pub fn add(&mut self, label: impl Into<String>, icon: char, choice: Choice) {
        self.rows.push(Row {
            label: label.into(),
            icon,
            choice: Some(choice),
            picture: None,
            rule: false,
        })
    }
    fn label(&mut self, label: impl Into<String>) {
        self.rows.push(Row {
            label: label.into(),
            icon: '\0',
            choice: None,
            picture: None,
            rule: false,
        })
    }
    fn divider(&mut self) {
        if self.rows.last().is_some_and(|r| !r.rule) {
            self.rows.push(Row {
                label: String::new(),
                icon: '\0',
                choice: None,
                picture: None,
                rule: true,
            })
        }
    }
    fn app(&mut self, app: &App, choice: Choice, s: &Shared) {
        self.add(&app.name, '\u{e71d}', choice);
        self.rows.last_mut().unwrap().picture = s.icons.get(&app.key).cloned();
    }
    pub fn header() -> Self {
        let mut menu = Self::default();
        menu.add("桌面设置", '\u{e713}', Choice::Run(Action::Settings));
        menu.add(
            "关于 Cove",
            '\u{e946}',
            Choice::Run(Action::Pane(Pane::About)),
        );
        menu.divider();
        for (action, icon) in [
            (Power::Lock, '\u{e72e}'),
            (Power::SignOut, '\u{f3b1}'),
            (Power::Sleep, '\u{e708}'),
            (Power::Hibernate, '\u{e7f8}'),
            (Power::Restart, '\u{e72c}'),
            (Power::Shutdown, '\u{e7e8}'),
        ] {
            if action == Power::Sleep {
                menu.divider()
            }
            let label = match action {
                Power::Lock => "锁屏".into(),
                Power::SignOut | Power::Restart | Power::Shutdown => format!("{}…", action.label()),
                _ => action.label().to_string(),
            };
            if action.available() {
                menu.add(label, icon, Choice::Power(action))
            } else {
                menu.rows.push(Row {
                    label: format!("{label}（系统未启用或不支持）"),
                    icon,
                    choice: None,
                    picture: None,
                    rule: false,
                })
            }
        }
        menu
    }
    pub fn settings(s: &Shared, order: &Order, hidden: bool) -> Self {
        let mut m = Self::default();
        m.add("桌面设置", '\u{e713}', Choice::Run(Action::Settings));
        m.add(
            "快捷设置",
            '\u{e9e9}',
            Choice::Run(Action::Pane(Pane::Controls)),
        );
        if s.tray_enabled {
            m.add(
                "后台应用",
                '\u{e70e}',
                Choice::Run(Action::Pane(Pane::Tray)),
            )
        }
        m.add("更换壁纸…", '\u{e91b}', Choice::Run(Action::Choose));
        m.add("检查更新…", '\u{e895}', Choice::Run(Action::Check));
        m.divider();
        m.add("刷新应用列表", '\u{e72c}', Choice::Refresh);
        if hidden {
            m.add("恢复在 Dock 隐藏的系统固定项", '\u{e718}', Choice::Unhide)
        }
        if !order.0.is_empty() {
            m.add("恢复系统顺序并解散所有组", '\u{e7a7}', Choice::Reset)
        }
        m.divider();
        m.add(
            if s.options.desktop {
                "切换到窗口预览"
            } else {
                "切换到独立桌面"
            },
            '\u{e7f4}',
            Choice::Run(Action::Toggle(Switch::Desktop)),
        );
        if s.options.desktop || s.options.hide_taskbar {
            m.add(
                if s.options.hide_taskbar {
                    "恢复 Windows 任务栏"
                } else {
                    "隐藏 Windows 任务栏"
                },
                '\u{e8a9}',
                Choice::Run(Action::Toggle(Switch::HideTaskbar)),
            );
        }
        m.add("退出 Cove", '\u{e8bb}', Choice::Run(Action::Exit));
        m
    }
    pub fn dock(a: &App, s: &Shared, order: &Order) -> Self {
        let mut m = Self::default();
        if a.group() {
            for member in &a.members {
                m.app(member, Choice::Select(member.clone()), s)
            }
        } else {
            let recent = shell::recent(a);
            if !recent.is_empty() {
                m.label("最近与常用");
                for file in recent {
                    let name = Path::new(&file)
                        .file_name()
                        .unwrap_or_default()
                        .to_string_lossy()
                        .to_string();
                    m.add(name, '\u{e8a5}', Choice::Recent(a.clone(), file));
                }
                m.divider()
            }
            if !a.windows.is_empty() {
                m.label("窗口");
                for w in a.windows.iter().take(6) {
                    m.add(
                        if w.title.trim().is_empty() {
                            &a.name
                        } else {
                            &w.title
                        },
                        if w.active { '\u{e73e}' } else { '\u{e737}' },
                        Choice::Switch(w.clone()),
                    );
                }
                if a.windows.len() > 6 {
                    m.add(
                        format!("查看全部 {} 个窗口", a.windows.len()),
                        '\u{e7c4}',
                        Choice::Cards(a.key.clone()),
                    )
                }
                m.divider()
            }
            if shell::can_start(a, false) {
                m.app(a, Choice::Start(a.clone()), s)
            }
            if shell::can_pin(a) {
                m.add(
                    if a.pinned() {
                        "从 Dock 取消固定"
                    } else {
                        "固定到 Dock"
                    },
                    if a.pinned() { '\u{e77a}' } else { '\u{e718}' },
                    Choice::Pin(a.clone()),
                )
            }
            if a.running() {
                if a.can_close() {
                    m.add(
                        if a.windows.len() > 1 {
                            "关闭所有窗口"
                        } else {
                            "关闭窗口"
                        },
                        '\u{e8bb}',
                        Choice::Close(a.clone()),
                    )
                } else {
                    m.add("逐个管理窗口", '\u{e7c4}', Choice::Cards(a.key.clone()))
                }
            }
        }
        if order.grouped(&a.id) || !order.0.is_empty() {
            m.divider();
            if order.grouped(&a.id) {
                m.add("解散应用组", '\u{e8f1}', Choice::Split(a.id.clone()))
            }
            m.add("恢复系统顺序并解散所有组", '\u{e7a7}', Choice::Reset)
        }
        if !a.group() {
            m.divider();
            m.add("显示更多选项", '\u{e712}', Choice::Shell(a.clone()))
        }
        m
    }
    pub fn tray(item: Option<&TrayItem>, open: bool, pins: bool) -> Self {
        let mut m = Self::default();
        if let Some(i) = item {
            m.label(&i.label);
            m.add(
                "应用原生菜单",
                '\u{e712}',
                Choice::Tray(i.key.clone(), tray::Button::Right),
            );
            m.add(
                "单击图标",
                '\u{e7c9}',
                Choice::Tray(i.key.clone(), tray::Button::Left),
            );
            m.add(
                if i.pinned {
                    "从顶栏取消固定"
                } else {
                    "固定到顶栏"
                },
                if i.pinned { '\u{e77a}' } else { '\u{e718}' },
                Choice::TrayPin(Some(i.key.clone())),
            );
        } else {
            m.add(
                if open {
                    "收起后台应用"
                } else {
                    "显示后台应用"
                },
                '\u{e70d}',
                Choice::Run(Action::Pane(Pane::Tray)),
            );
            if pins {
                m.add("取消全部固定", '\u{e77a}', Choice::TrayPin(None))
            }
        }
        m.divider();
        m.add("刷新托盘图标", '\u{e72c}', Choice::Rescan);
        m
    }
    pub fn edit(tiles: &[Tile; 4], slot: Option<usize>) -> Self {
        let mut m = Self::default();
        if let Some(slot) = slot {
            m.label(format!("替换第 {} 个按钮", slot + 1));
            for tile in Tile::ALL {
                let (name, icon, _) = tile.spec();
                let label = match tiles.iter().position(|v| *v == tile) {
                    Some(i) if i == slot => format!("{name}   ·   当前"),
                    Some(i) => format!("{name}   ·   与第 {} 个交换", i + 1),
                    None => name.into(),
                };
                m.add(label, icon, Choice::Assign(slot, tile));
            }
        } else {
            m.label("选择位置，再替换或交换按钮");
            for (i, tile) in tiles.iter().enumerate() {
                let (name, glyph, _) = tile.spec();
                m.add(
                    format!("{}   {name}                 ›", i + 1),
                    glyph,
                    Choice::Slot(i),
                );
            }
            m.divider();
            m.add("恢复默认布局", '\u{e7a7}', Choice::Defaults)
        }
        m
    }
    pub fn network() -> Self {
        let mut m = Self::default();
        for (name, page) in [
            ("显示可用网络…", "ms-availablenetworks:"),
            ("Wi-Fi 设置…", "ms-settings:network-wifi"),
            ("以太网…", "ms-settings:network-ethernet"),
            ("网络和 Internet 设置…", "ms-settings:network-status"),
        ] {
            m.add(name, '\u{e701}', Choice::Link(page))
        }
        m
    }
    pub fn bluetooth(devices: &[String]) -> Self {
        let mut m = Self::default();
        for d in devices {
            m.label(format!("{d}   ·   已连接"))
        }
        m.divider();
        m.add("添加设备…", '\u{e710}', Choice::Pair);
        m.add(
            "连接或断开设备…",
            '\u{e702}',
            Choice::Link("ms-settings:bluetooth"),
        );
        m
    }
    pub fn outputs(devices: &[audio::Device]) -> Self {
        let mut m = Self::default();
        if devices.is_empty() {
            m.label("未检测到输出设备")
        }
        for d in devices {
            let suffix = match (d.console, d.media) {
                (true, false) => "   ·   系统",
                (false, true) => "   ·   媒体",
                _ => "",
            };
            m.add(
                format!("{}{suffix}", d.name),
                if d.console && d.media {
                    '\u{e73e}'
                } else {
                    '\u{e995}'
                },
                Choice::Output(d.id.clone()),
            );
        }
        m.divider();
        m.add("声音设置…", '\u{e713}', Choice::Link("ms-settings:sound"));
        m
    }
    pub fn mixers() -> Self {
        let mut m = Self::default();
        let channels = audio::mixers().unwrap_or_default();
        if channels.is_empty() {
            m.label("当前设备没有可调节的应用")
        }
        for (i, channel) in channels.iter().enumerate() {
            m.add(&channel.name, '\0', Choice::Mix(i));
        }
        m.mixers = channels;
        m.divider();
        m.add(
            "Windows 音量混合器…",
            '\u{e713}',
            Choice::Link("ms-settings:apps-volume"),
        );
        m
    }
    fn width(&self) -> f32 {
        if !self.mixers.is_empty() {
            370.
        } else {
            let longest = self
                .rows
                .iter()
                .map(|row| {
                    row.label
                        .chars()
                        .map(|ch| if ch.is_ascii() { 8.2 } else { 14.5 })
                        .sum::<f32>()
                })
                .fold(0., f32::max);
            (longest + 69.).clamp(232., 386.)
        }
    }
    fn layout(&self, max: f32, first: usize) -> Vec<(usize, Rect)> {
        let mut hits = Vec::new();
        let mut y = 6.;
        let w = self.width();
        for (i, row) in self.rows.iter().enumerate().skip(first) {
            let h = row.height();
            if y + h > max - 6. {
                break;
            }
            hits.push((i, rect(5., y, w - 10., h)));
            y += h;
        }
        hits
    }
    fn draw(&self, c: &Canvas, r: Rect, hits: &[(usize, Rect)], hot: Option<usize>, dark: bool) {
        let (bg, ink, muted, rule, hover) = if dark {
            (0xff2c2c2c, WHITE, 0xffc5c5c5, 0xff444444, 0xff414141)
        } else {
            (0xfff9f9f9, 0xff1b1b1b, 0xff606060, 0xffe2e2e2, 0xffeaeaea)
        };
        for i in (1..=10).rev() {
            c.fill(
                r.inset(-(i as f32)).offset(0., 2.),
                10. + i as f32,
                alpha(0xff0c1220, ((11 - i) * 2) as u8),
            )
        }
        c.fill(r, 10., bg);
        c.border(
            r.inset(0.5),
            10.,
            1.,
            if dark { 0xff555555 } else { 0xffc9ced8 },
        );
        for &(i, area) in hits {
            let row = &self.rows[i];
            let b = area.offset(r.x, r.y);
            let y = b.mid().y;
            if row.rule {
                c.line(b.x + 6., y, b.right() - 6., y, 0.8, rule);
                continue;
            }
            if hot == Some(i) && row.choice.is_some() {
                c.fill(b.inset(1.), 6., hover)
            }
            let color = if row.choice.is_none() { muted } else { ink };
            if let Some(Choice::Mix(n)) = row.choice {
                let mixer = &self.mixers[n];
                c.symbol(
                    if mixer.muted { '\u{e74f}' } else { '\u{e995}' },
                    b.x + 18.,
                    y,
                    16.,
                    color,
                );
                c.label(&row.label, rect(b.x + 36., b.y, 122., b.h), 13., color);
                let slider = rect(b.x + 167., y - 2., b.w - 216., 4.);
                c.fill(slider, 2., if dark { 0xff626263 } else { 0xffc1c6cd });
                let amount = slider.w * mixer.level as f32 / 100.;
                let tint = if mixer.muted {
                    muted
                } else if dark {
                    0xff67bcff
                } else {
                    BLUE
                };
                c.fill(rect(slider.x, slider.y, amount, 4.), 2., tint);
                c.dot(slider.x + amount, y, 6., tint);
                c.center(
                    &format!("{}", mixer.level),
                    rect(b.right() - 43., b.y, 40., b.h),
                    12.,
                    color,
                );
            } else if row.icon == '\0' {
                c.bold(
                    &row.label,
                    rect(b.x + 11., b.y, b.w - 22., b.h),
                    12.5,
                    color,
                )
            } else {
                if let Some(icon) = &row.picture {
                    c.image(icon, rect(b.x + 8., y - 10., 20., 20.), 1.)
                } else {
                    c.symbol(row.icon, b.x + 18., y, 16., color)
                }
                c.label(&row.label, rect(b.x + 37., b.y, b.w - 44., b.h), 14., color);
            }
        }
        if hits.len() < self.rows.len() {
            let h = (r.h - 18.) * hits.len() as f32 / self.rows.len() as f32;
            let y = (r.h - 18.) * hits.first().map_or(0, |h| h.0) as f32 / self.rows.len() as f32;
            c.fill(rect(r.right() - 5., r.y + 9. + y, 2., h), 1., muted)
        }
    }
}
pub struct Popup {
    pub panel: Surface,
    pub view: usize,
    pub anchor: POINT,
    pub bounds: Bounds,
    list: List,
    hits: Vec<(usize, Rect)>,
    hot: Option<usize>,
    pub pressed: Option<usize>,
    pub drag: Option<usize>,
    width: f32,
    height: f32,
    k: f32,
    dark: bool,
}
impl Popup {
    pub fn new(
        list: List,
        view: usize,
        v: &View,
        anchor: POINT,
        above: bool,
        keyboard: bool,
        activate: bool,
    ) -> WinResult<Self> {
        let k = v.scene.scale;
        let width = list.width();
        let max = (v.area.h() as f32 / k - 32.).max(70.);
        let total = 12. + list.rows.iter().map(Row::height).sum::<f32>();
        let height = total.min(max);
        let hits = list.layout(height, 0);
        let p = v.point(anchor);
        let x = (p.x - if above { width * 0.5 } else { 7. })
            .clamp(10., (v.scene.dock.width - width - 10.).max(10.));
        let y = if above || p.y + height > v.scene.dock.height - 12. {
            p.y - height - 7.
        } else {
            p.y + 6.
        };
        let y = y.clamp(12., (v.scene.dock.height - height - 12.).max(12.));
        let bounds = v.physical(rect(x, y, width, height));
        let panel = Surface::new("Cove · 菜单", false)?;
        let dark = registry(
            r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme",
            windows_sys::Win32::System::Registry::RRF_RT_REG_DWORD,
        )
        .is_some_and(|v| v == [0; 4]);
        let hot = if keyboard {
            list.rows.iter().position(|r| r.choice.is_some())
        } else {
            None
        };
        let mut this = Self {
            panel,
            view,
            anchor,
            bounds,
            list,
            hits,
            hot,
            pressed: None,
            drag: None,
            width,
            height,
            k,
            dark,
        };
        this.paint()?;
        if activate {
            unsafe {
                SetForegroundWindow(this.panel.window.0);
                SetFocus(this.panel.window.0);
            }
        }
        Ok(this)
    }
    pub fn paint(&mut self) -> WinResult<()> {
        let pad = (13. * self.k).ceil() as i32;
        let b = self.bounds;
        let full = Bounds::new(b.left - pad, b.top - pad, b.w() + 2 * pad, b.h() + 2 * pad);
        let offset = pad as f32 / self.k;
        let c = self.panel.begin(full, self.k, Point::default())?;
        self.list.draw(
            c,
            rect(offset, offset, self.width, self.height),
            &self.hits,
            self.hot,
            self.dark,
        );
        self.panel.show(true)
    }
    pub fn hit(&self, p: POINT) -> Option<usize> {
        let p = local(self.bounds, self.k, p);
        self.hits
            .iter()
            .find(|(i, b)| b.contains(p) && self.list.rows[*i].choice.is_some())
            .map(|v| v.0)
    }
    pub fn hover(&mut self, p: POINT) {
        if let Some(i) = self.drag {
            self.volume(i, p);
            return;
        }
        let h = self.hit(p);
        if self.hot != h {
            self.hot = h;
            let _ = self.paint();
        }
    }
    pub fn step(&mut self, back: bool) {
        let len = self.list.rows.len();
        if len == 0 {
            return;
        }
        let mut i = self.hot.unwrap_or(if back { 0 } else { len - 1 });
        for _ in 0..len {
            i = if back {
                (i + len - 1) % len
            } else {
                (i + 1) % len
            };
            if self.list.rows[i].choice.is_none() {
                continue;
            }
            self.hot = Some(i);
            if !self.hits.iter().any(|(n, _)| *n == i) {
                let start = if back {
                    i
                } else {
                    i.saturating_sub(self.hits.len().saturating_sub(1))
                };
                self.hits = self.list.layout(self.height, start);
                if !self.hits.iter().any(|(n, _)| *n == i) {
                    self.hits = self.list.layout(self.height, i)
                }
            }
            let _ = self.paint();
            break;
        }
    }
    pub fn scroll(&mut self, back: bool, p: POINT) {
        if let Some(i) = self.hit(p)
            && let Some(Choice::Mix(n)) = self.list.rows[i].choice
        {
            self.adjust(n, if back { 2 } else { -2 });
            return;
        }
        let first = self.hits.first().map_or(0, |h| h.0);
        let start = if back {
            first.saturating_sub(2)
        } else {
            if self
                .hits
                .last()
                .is_some_and(|v| v.0 + 1 == self.list.rows.len())
            {
                return;
            }
            (first + 2).min(self.list.rows.len().saturating_sub(1))
        };
        self.hits = self.list.layout(self.height, start);
        self.hot = self.hit(p);
        let _ = self.paint();
    }
    pub fn current(&self) -> Option<Choice> {
        self.hot.and_then(|i| self.list.rows[i].choice.clone())
    }
    pub fn choice(&self, p: POINT) -> Option<Choice> {
        let i = self.hit(p)?;
        if self.pressed != Some(i) {
            return None;
        }
        let choice = self.list.rows[i].choice.clone()?;
        Some(if let Choice::Mix(n) = choice {
            Choice::Mute(n)
        } else {
            choice
        })
    }
    pub fn press(&mut self, p: POINT) {
        self.pressed = self.hit(p);
        if let Some(i) = self.pressed
            && let Some(Choice::Mix(n)) = self.list.rows[i].choice
            && local(self.bounds, self.k, p).x > 159.
        {
            self.drag = Some(n);
            self.volume(n, p);
        }
    }
    fn volume(&mut self, n: usize, p: POINT) {
        let value = ((local(self.bounds, self.k, p).x - 172.) / (self.width - 226.) * 100.)
            .round()
            .clamp(0., 100.) as u8;
        if self.list.mixers[n].level != value {
            self.list.mixers[n].set(Some(value));
            let _ = self.paint();
        }
    }
    pub fn adjust(&mut self, n: usize, offset: i32) {
        let m = &mut self.list.mixers[n];
        m.set(if offset == 0 {
            None
        } else {
            Some((m.level as i32 + offset).clamp(0, 100) as u8)
        });
        let _ = self.paint();
    }
}
pub fn render_header_menu(c: &Canvas) {
    let list = List::header();
    let hits = list.layout(580., 0);
    let h = hits.last().map_or(0., |v| v.1.bottom() + 6.);
    list.draw(c, rect(14., 42., list.width(), h), &hits, None, false);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn power_commands_stay_in_the_header_only() {
        let top = List::header();
        let settings = List::settings(&ui::sample::demo(), &Order::default(), false);
        for action in [Power::Lock, Power::SignOut, Power::Restart, Power::Shutdown] {
            let contains = |list: &List| {
                list.rows
                    .iter()
                    .any(|row| matches!(row.choice, Some(Choice::Power(p)) if p == action))
            };
            assert!(contains(&top));
            assert!(!contains(&settings));
        }
    }
}
