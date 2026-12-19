use super::*;
fn slider(a: Action) -> bool {
    matches!(a, Action::VolumeSlider | Action::BrightnessSlider)
}
fn identity_at(v: &View, s: &Shared, p: POINT) -> Action {
    v.scene.hit(v.point(p), s)
}
fn action_slot(v: &View, cmd: Action, s: &Shared) -> Option<usize> {
    (0..v.scene.dock.count).find(|&i| v.scene.slot(i, s) == cmd)
}
fn dragged(from: POINT, to: POINT, k: f32) -> bool {
    (from.x - to.x).abs().max((from.y - to.y).abs()) as f32 >= 5. * k
}
fn drag_target(a: Action, b: Action) -> bool {
    match (a, b) {
        (Action::App(i), Action::App(j)) | (Action::Tray(i), Action::Tray(j)) => i != j,
        _ => false,
    }
}
fn merge(since: u64, now: u64) -> bool {
    now.saturating_sub(since) >= 520
}
impl Cove {
    pub(super) fn at(&self, i: usize, p: Point) -> POINT {
        let v = &self.views[i];
        POINT {
            x: v.area.left + (p.x * v.scene.scale).round() as i32,
            y: v.area.top + (p.y * v.scene.scale).round() as i32,
        }
    }
    fn button_down(&mut self, i: usize, m: &Msg) {
        self.cancel();
        let v = &self.views[i];
        let p = m.p;
        let action = identity_at(v, &self.s, p);
        if self.cards.as_ref().is_some_and(|c| {
            action != Action::App(v.scene.preview.unwrap_or(usize::MAX)) || c.view != i
        }) {
            self.close_cards()
        }
        for j in 0..self.views.len() {
            if j != i {
                self.close(j)
            }
        }
        if action == Action::None {
            if self.views[i].scene.pane == Pane::None
                || !self.views[i]
                    .scene
                    .panel_rect(&self.s)
                    .contains(self.views[i].point(p))
            {
                self.close(i)
            }
            return;
        }
        self.press = Some(Press {
            view: i,
            action,
            pos: p,
            identity: Identity::new(action, &self.s),
            double: m.msg == WM_LBUTTONDBLCLK,
            dragging: false,
            target: None,
            since: self.stamp,
        });
        if !self.smoke {
            unsafe {
                SetCapture(m.h);
            }
        }
        if slider(action) {
            self.slider(i, action, p)
        }
    }
    fn drag(&mut self, p: POINT) {
        let Some(press) = &self.press else { return };
        let (i, action) = (press.view, press.action);
        if slider(action) {
            self.slider(i, action, p);
            return;
        }
        if !matches!(action, Action::App(_) | Action::Tray(_)) {
            return;
        }
        if !press.dragging && !dragged(press.pos, p, self.views[i].scene.scale) {
            return;
        }
        if !press.dragging {
            self.close_cards()
        }
        let press = self.press.as_mut().unwrap();
        press.dragging = true;
        let v = &mut self.views[i];
        let hit = identity_at(v, &self.s, p);
        let hit = match hit {
            Action::Pin(n) => Action::Tray(n),
            _ => hit,
        };
        let target = drag_target(action, hit).then_some(hit);
        if press.target != target {
            press.target = target;
            press.since = self.stamp
        }
        if let Action::App(n) = action {
            v.scene.drag = Some(n);
            v.scene.target = if let Some(Action::App(j)) = target {
                Some(j)
            } else {
                None
            };
            v.scene.merging = target.is_some() && merge(press.since, self.stamp);
            v.dirty |= BODY;
        } else {
            v.dirty |= PANEL | HEADER
        }
    }
    fn button_up(&mut self, p: POINT, alt: bool) {
        self.drag(p);
        let Some(press) = self.press.take() else {
            return;
        };
        let i = press.view;
        if !self.smoke {
            unsafe {
                ReleaseCapture();
            }
        }
        let v = &mut self.views[i];
        let hit = identity_at(v, &self.s, p);
        v.scene.target = None;
        v.scene.drag = None;
        v.scene.merging = false;
        v.dirty |= BODY;
        if v.scene.blocked || press.identity != Identity::new(press.action, &self.s) {
            return;
        }
        if press.dragging {
            match (press.action, press.target) {
                (Action::App(a), Some(Action::App(b))) => {
                    let from = &self.s.apps[a].id;
                    let to = &self.s.apps[b].id;
                    self.order
                        .arrange(&self.raw, from, to, merge(press.since, self.stamp));
                    self.arrange();
                }
                (Action::Tray(a), Some(Action::Tray(b))) => {
                    if let Some(t) = &mut self.tray {
                        t.move_item(&self.s.tray, a, b);
                        self.rescan_tray()
                    }
                }
                _ => (),
            }
        } else if hit == press.action && !slider(hit) {
            if let Action::Tray(n) = hit
                && let Some(item) = self.s.tray.get(n)
            {
                let id = item.key.clone();
                if alt {
                    self.pin_tray(Some(&id))
                } else {
                    self.tray_action(
                        i,
                        &id,
                        if press.double {
                            tray::Button::Double
                        } else {
                            tray::Button::Left
                        },
                        p,
                        true,
                    )
                }
            } else if hit != Action::StartMenu || !press.double {
                self.action(i, hit, p)
            }
        }
    }
    fn menu_mouse(&mut self, m: &Msg) {
        let Some(menu) = &mut self.menu else { return };
        match m.msg {
            WM_MOUSEMOVE => menu.hover(m.p),
            WM_LBUTTONDOWN | WM_LBUTTONDBLCLK => {
                if !menu.bounds.contains(m.p) {
                    self.menu = None;
                    return;
                }
                menu.press(m.p);
                if !self.smoke {
                    unsafe {
                        SetCapture(m.h);
                    }
                }
            }
            WM_MOUSEWHEEL => menu.scroll((m.w >> 16) as i16 > 0, m.p),
            WM_LBUTTONUP => {
                if !self.smoke {
                    unsafe {
                        ReleaseCapture();
                    }
                }
                if menu.drag.take().is_none() {
                    if let Some(choice) = menu.choice(m.p) {
                        self.choice(choice)
                    } else {
                        self.menu = None
                    }
                } else {
                    menu.pressed = None
                }
            }
            _ => (),
        }
    }
    fn cards_mouse(&mut self, m: &Msg) {
        let Some(c) = &mut self.cards else { return };
        let hit = c.hit(m.p);
        match m.msg {
            WM_MOUSEMOVE => c.hover(m.p, &self.s),
            WM_MOUSEWHEEL => c.step(if (m.w >> 16) as i16 > 0 { -1 } else { 1 }, &self.s),
            WM_LBUTTONDOWN | WM_LBUTTONDBLCLK => c.pressed = hit,
            WM_LBUTTONUP if c.pressed == hit => {
                c.pressed = cards::Hit::None;
                let i = c.view;
                match hit {
                    cards::Hit::Step(dir) => c.step(dir, &self.s),
                    cards::Hit::Select(n) if c.app.group() => {
                        let member = c.app.members[n].clone();
                        self.close_cards();
                        self.select(i, &member, false)
                    }
                    cards::Hit::Select(n) => {
                        let w = c.app.windows[n].clone();
                        self.close_all();
                        if !self.smoke {
                            shell::activate(&w, false);
                        }
                    }
                    cards::Hit::Close(n) => {
                        let w = c.app.windows[n].clone();
                        self.close_cards();
                        if self.trial {
                            self.warn("独立试用不会关闭其他应用的窗口。")
                        } else {
                            shell::close(&w);
                        }
                    }
                    _ => (),
                }
            }
            _ => (),
        }
    }
    pub(super) fn mouse_event(&mut self, m: Msg) {
        // A full-screen transition can precede its coalesced window event.
        // Recheck before a stale input plane could open any new popup.
        if self.s.options.desktop
            && !self.smoke
            && matches!(
                m.msg,
                WM_LBUTTONDOWN | WM_LBUTTONDBLCLK | WM_RBUTTONUP | WM_MBUTTONUP
            )
        {
            self.visibility()
        }
        if self.menu.as_ref().is_some_and(|v| v.panel.window.0 == m.h) {
            self.menu_mouse(&m);
            return;
        }
        if self.cards.as_ref().is_some_and(|v| v.window.0 == m.h) {
            self.cards_mouse(&m);
            return;
        }
        let Some(i) = self.views.iter().position(|v| v.owns(m.h)) else {
            return;
        };
        if self.views[i].scene.blocked {
            return;
        }
        if self.menu.is_some() {
            if m.msg == WM_MOUSEMOVE {
                return;
            }
            self.menu = None;
        }
        let action = identity_at(&self.views[i], &self.s, m.p);
        match m.msg {
            WM_MOUSEMOVE => {
                self.due.pointer = 0;
                if self.press.is_some() {
                    self.drag(m.p)
                }
            }
            WM_LBUTTONDOWN | WM_LBUTTONDBLCLK => self.button_down(i, &m),
            WM_LBUTTONUP => self.button_up(m.p, m.alt),
            WM_RBUTTONUP => {
                self.cancel();
                self.context(i, action, m.p, m.shift, m.ctrl, false)
            }
            WM_MBUTTONUP => match action {
                Action::App(n) => {
                    if let Some(a) = self.s.apps.get(n).cloned() {
                        self.start(&a, &[])
                    }
                }
                Action::Tray(n) => {
                    if let Some(t) = self.s.tray.get(n) {
                        self.tray_action(i, &t.key.clone(), tray::Button::Middle, m.p, true)
                    }
                }
                _ => (),
            },
            WM_CONTEXTMENU if m.l == -1 => self.keyboard_context(i),
            WM_MOUSEWHEEL => {
                let dir = if (m.w >> 16) as i16 > 0 { -1 } else { 1 };
                let page = self.views[i].scene.pane;
                match action {
                    Action::Status(Tile::Sound)
                    | Action::Volume(_)
                    | Action::VolumeSlider
                    | Action::Mute => self.action(i, Action::Volume(-2 * dir), m.p),
                    Action::Brightness(_) | Action::BrightnessSlider => {
                        self.action(i, Action::Brightness(-5 * dir), m.p)
                    }
                    _ if matches!(page, Pane::More | Pane::Tray) => {
                        self.action(i, Action::Page(dir), m.p)
                    }
                    _ => (),
                }
            }
            _ => (),
        }
    }
    pub(super) fn anchor(&self, i: usize, a: Action) -> POINT {
        let v = &self.views[i];
        let p = v
            .scene
            .panel_hits
            .iter()
            .chain(&v.scene.header_hits)
            .find(|(_, cmd)| *cmd == a)
            .map(|(r, _)| r.mid())
            .or_else(|| action_slot(v, a, &self.s).map(|n| v.scene.dock.tile(n).mid()))
            .unwrap_or_else(|| v.scene.dock.plate().mid());
        self.at(i, p)
    }
    fn keyboard_context(&mut self, i: usize) {
        let v = &self.views[i];
        let action = if v.scene.focused == Action::None {
            Action::Settings
        } else {
            v.scene.focused
        };
        self.context(i, action, self.anchor(i, action), false, true, true)
    }
    pub(super) fn keypress(&mut self, m: Msg) {
        let key = m.w as u16;
        if let Some(menu) = &mut self.menu {
            match key {
                VK_ESCAPE => self.menu = None,
                VK_TAB | VK_UP | VK_DOWN => menu.step(key == VK_UP || key == VK_TAB && m.shift),
                VK_LEFT | VK_RIGHT => {
                    if let Some(Choice::Mix(n)) = menu.current() {
                        menu.adjust(n, if key == VK_LEFT { -2 } else { 2 })
                    }
                }
                VK_RETURN | VK_SPACE => {
                    if let Some(choice) = menu.current() {
                        self.choice(choice)
                    }
                }
                _ => (),
            }
            return;
        }
        let i = self
            .views
            .iter()
            .position(|v| v.owns(m.h))
            .unwrap_or_else(|| self.target(cursor()));
        if self.views[i].scene.blocked {
            return;
        }
        let focus = self.views[i].scene.focused;
        let p = self.anchor(i, focus);
        match key {
            VK_ESCAPE => {
                self.cancel();
                self.close_all();
                let v = &mut self.views[i];
                v.scene.dock.leave();
                v.scene.focused = Action::None;
                v.dirty = ALL;
            }
            VK_F1 => self.reveal(i, Pane::About, true),
            VK_F2 => self.action(i, Action::Settings, p),
            VK_F3 => self.reveal(i, Pane::Controls, true),
            VK_F5 => self.refresh(),
            VK_F10 if m.shift => self.keyboard_context(i),
            VK_O if m.ctrl => self.action(i, Action::Choose, p),
            VK_LEFT | VK_RIGHT if slider(focus) => {
                let d = if key == VK_LEFT { -2 } else { 2 };
                self.action(
                    i,
                    if focus == Action::VolumeSlider {
                        Action::Volume(d)
                    } else {
                        Action::Brightness(d)
                    },
                    p,
                )
            }
            VK_TAB | VK_LEFT | VK_RIGHT | VK_UP | VK_DOWN => {
                let v = &mut self.views[i];
                v.scene.dock.reveal.show(true, self.s.options.animate);
                v.scene.keyboard(
                    m.shift && key == VK_TAB || matches!(key, VK_LEFT | VK_UP),
                    &self.s,
                );
                v.dirty = ALL;
            }
            VK_RETURN | VK_SPACE if focus == Action::StartMenu && m.l & (1 << 30) != 0 => (),
            VK_RETURN | VK_SPACE if focus != Action::None => self.action(i, focus, p),
            _ => (),
        }
    }
}

impl Cove {
    fn tray_retry(&mut self) {
        let Some(retry) = self.retry.take() else {
            return;
        };
        if self
            .tray
            .as_ref()
            .is_some_and(|t| t.menu_visible(&retry.key, retry.point))
        {
            return;
        }
        if retry.when > self.stamp {
            self.retry = Some(retry);
            return;
        }
        if !self.views[retry.view].scene.blocked
            && self.s.tray.iter().any(|v| v.key == retry.key)
            && !gestures::busy()
        {
            self.tray_menu(retry.view, retry.point, Some(&retry.key))
        }
    }
    fn outside(&mut self, p: POINT) {
        let h = unsafe { WindowFromPoint(p) };
        let ours = self.views.iter().any(|v| v.owns(h))
            || self.menu.as_ref().is_some_and(|v| v.panel.window.0 == h)
            || self.cards.as_ref().is_some_and(|v| v.window.0 == h);
        if !ours {
            let keep_tray = self.retry.is_some() || class(h) == "#32768";
            self.dismiss();
            self.cancel();
            for i in 0..self.views.len() {
                if keep_tray && self.views[i].scene.pane == Pane::Tray {
                    continue;
                }
                self.close(i);
                let v = &mut self.views[i];
                v.scene.dock.leave();
                v.scene.focused = Action::None;
            }
            self.ignore_click_until = self.stamp + 360;
        }
    }
    pub(super) fn pointer(&mut self, p: POINT) {
        let t = self.stamp;
        let changed = p.x != self.pos.x || p.y != self.pos.y;
        self.pos = p;
        let buttons = !self.smoke && (key(VK_LBUTTON) || key(VK_RBUTTON) || key(VK_MBUTTON));
        if buttons && !self.last_buttons && !self.empty() {
            self.outside(p)
        }
        self.last_buttons = buttons;
        if self.press.is_some() {
            if !self.smoke
                && !key(if unsafe { GetSystemMetrics(SM_SWAPBUTTON) } != 0 {
                    VK_RBUTTON
                } else {
                    VK_LBUTTON
                })
            {
                self.button_up(p, key(VK_MENU))
            } else {
                self.drag(p)
            }
        }
        if self.retry.is_some() {
            self.tray_retry()
        }
        let fine = !self.empty()
            || self.s.options.desktop
                && (self.s.options.dock_auto_hide || self.s.options.task_view_hot_corner);
        let mut next = if fine { 35 } else { 175 };
        let mut preview = None;
        let mut keep_cards = false;
        let mut tip = None;
        let mut corner = false;
        let alt = key(VK_SHIFT);
        let gesture_blocked = !self.empty() || gesture_block(self, buttons);
        let opt = &self.s.options;
        for (i, v) in self.views.iter_mut().enumerate() {
            if v.scene.blocked {
                continue;
            }
            let mut at = if v.area.contains(p) {
                v.point(p)
            } else {
                Point::OUT
            };
            let over_cards = self
                .cards
                .as_ref()
                .is_some_and(|c| c.view == i && c.bounds.contains(p));
            let menu = self.menu.is_some();
            if menu
                || over_cards
                || !self.smoke
                    && v.normal()
                    && at != Point::OUT
                    && unsafe { WindowFromPoint(p) } != v.main()
                    && self.press.is_none()
            {
                at = Point::OUT
            }
            let pass = alt && at.y >= 0. && at.y <= 36.;
            if v.scene.pass_header != pass {
                v.scene.pass_header = pass;
                v.dirty |= HEADER
            }
            let before = v.scene.dock;
            let hold = v.scene.pane != Pane::None
                || v.scene.preview.is_some()
                || v.file_target.is_some()
                || v.scene.dock.keyboard
                || self.press.as_ref().is_some_and(|q| q.view == i)
                || self.menu.as_ref().is_some_and(|q| q.view == i);
            let visible = v.trigger.visible(
                t,
                opt.desktop && opt.dock_auto_hide,
                false,
                hold,
                at,
                before,
            );
            if (before.reveal.goal > 0.) != visible {
                v.scene.dock.reveal.show(visible, opt.animate);
                v.dirty |= BODY;
                v.zones(&self.s);
            }
            if opt.desktop
                && opt.task_view_hot_corner
                && v.corner.sample(t, before.width, at, gesture_blocked)
            {
                corner = true;
            }
            if before.plate().inset(-60.).contains(at)
                || at.y >= 0. && at.y < 40.
                || before.tracking
            {
                next = next.min(23)
            }
            let old = v.scene.hover;
            let hover = v.scene.hit(at, &self.s);
            let moving = at != v.scene.pointer;
            if hover != old {
                v.hover_since = t;
                self.tip = None;
                v.dirty |= HEADER | PANEL;
                if before.contains(at) || before.tracking {
                    v.dirty |= BODY
                }
            }
            if moving {
                if at != Point::OUT && changed {
                    v.scene.focused = Action::None;
                    if v.scene.dock.keyboard {
                        v.scene.dock.leave();
                        v.dirty |= BODY
                    }
                }
                if opt.animate && opt.finish() == Finish::Liquid {
                    let pad = before.plate().inset(-ui::glass::LIGHT_REACH);
                    if pad.contains(at) || pad.contains(v.scene.pointer) {
                        v.dirty |= BODY
                    }
                    if v.scene.pane != Pane::None {
                        v.dirty |= PANEL
                    }
                }
            }
            v.scene.hover = hover;
            v.scene.pointer = at;
            let on_dock = v.scene.dock.contains(at);
            if !v.scene.dock.keyboard && !over_cards {
                if on_dock {
                    v.scene.dock.track(at, opt.zoom)
                } else {
                    v.scene.dock.leave()
                }
                if before.hover != v.scene.dock.hover
                    || before.tracking != v.scene.dock.tracking
                    || before.focus.goal != v.scene.dock.focus.goal
                {
                    v.dirty |= BODY
                }
            }
            if let Some(c) = self.cards.as_ref().filter(|c| c.view == i) {
                if over_cards
                    || on_dock && hover == Action::App(v.scene.preview.unwrap_or(usize::MAX))
                {
                    v.preview_until = t + 355;
                }
                keep_cards =
                    over_cards || t < v.preview_until || c.pinned && v.area.contains(p) && !buttons;
            }
            if !menu
                && !buttons
                && self.press.is_none()
                && v.file_target.is_none()
                && self.cards.is_none()
            {
                if let Action::App(n) = hover
                    && on_dock
                    && v.scene.pane == Pane::None
                    && t.saturating_sub(v.hover_since) >= 350
                    && self.s.apps.get(n).is_some_and(|a| a.running() || a.group())
                {
                    preview = Some((i, n));
                }
                if t.saturating_sub(v.hover_since) >= 470 {
                    let text = match hover {
                        Action::Media => self.s.capsule().map(|track| track.label()),
                        Action::Tray(n) => self.s.tray.get(n).map(|item| {
                            if item.tooltip.is_empty() {
                                item.label.clone()
                            } else {
                                item.tooltip.clone()
                            }
                        }),
                        Action::Status(Tile::Power) => {
                            self.s.status.battery.map(|n| format!("电池  {n}%"))
                        }
                        Action::Status(Tile::Sound) => self.s.status.volume.map(|n| {
                            if self.s.status.muted {
                                "已静音".into()
                            } else {
                                format!("音量  {n}%")
                            }
                        }),
                        _ => None,
                    };
                    if let Some(text) = text {
                        tip = Some((i, text))
                    }
                }
            }
        }
        if corner && !self.trial {
            gestures::shortcut(true);
        }
        if !keep_cards {
            self.close_cards()
        }
        if let Some((i, n)) = preview {
            self.cards(i, n, false)
        }
        if let Some((i, text)) = tip {
            if self.tip.is_none() && !text.trim().is_empty() {
                self.tip = cards::tooltip(&self.views[i], p, &text).ok()
            }
        } else {
            self.tip = None
        }
        if self.views.iter().all(|v| v.scene.blocked) {
            next = 480
        }
        self.due.pointer = t + next;
    }
}
fn gesture_block(c: &Cove, pressed: bool) -> bool {
    c.stamp < c.ignore_click_until
        || pressed
        || c.s.options.task_view_hot_corner && gestures::busy()
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn reorder_then_dwell_to_merge() {
        assert!(!drag_target(Action::App(3), Action::App(3)));
        assert!(!drag_target(Action::App(3), Action::Tray(2)));
        assert!(drag_target(Action::App(3), Action::App(2)));
        assert!(!merge(10, 529));
        assert!(merge(10, 530));
    }
}
