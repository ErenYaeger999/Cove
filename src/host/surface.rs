//! Independent top-level layers for bounded updates. An alpha-only window holds
//! the actual hits, so the shadow and unused areas always pass clicks through.
use super::*;
pub(super) const HEADER: u8 = 1;
pub(super) const BODY: u8 = 2;
pub(super) const PANEL: u8 = 4;
pub(super) const ALL: u8 = 7;
pub(super) fn pixels(area: Bounds, k: f32, r: Rect) -> Bounds {
    Bounds::new(
        area.left + (r.x * k).round() as i32,
        area.top + (r.y * k).round() as i32,
        (r.w * k).round().max(1.) as i32,
        (r.h * k).round().max(1.) as i32,
    )
}
pub(super) fn client(hwnd: HWND) -> Option<Bounds> {
    unsafe {
        let mut r = RECT::default();
        if GetClientRect(hwnd, &mut r) == 0 || r.right <= 0 || r.bottom <= 0 {
            return None;
        }
        let mut p = POINT::default();
        if ClientToScreen(hwnd, &mut p) == 0 {
            return None;
        }
        Some(Bounds::new(p.x, p.y, r.right, r.bottom))
    }
}
pub(super) fn local(b: Bounds, k: f32, p: POINT) -> Point {
    Point {
        x: (p.x - b.left) as f32 / k,
        y: (p.y - b.top) as f32 / k,
    }
}
pub(super) fn canvas(slot: &mut Option<Canvas>, b: Bounds, k: f32) -> WinResult<&mut Canvas> {
    if slot
        .as_ref()
        .is_none_or(|c| c.width != b.w() || c.height != b.h() || k != c.scale)
    {
        *slot = Some(Canvas::new(b.w(), b.h(), k)?)
    }
    Ok(slot.as_mut().unwrap())
}
pub(super) fn display(hwnd: HWND, top: bool) {
    unsafe {
        if IsWindowVisible(hwnd) == 0 || top {
            SetWindowPos(
                hwnd,
                HWND_TOPMOST,
                0,
                0,
                0,
                0,
                SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW | SWP_NOOWNERZORDER,
            );
        }
    }
}
pub(super) struct Surface {
    pub window: Native,
    pub canvas: Option<Canvas>,
    pub bounds: Bounds,
}
impl Surface {
    pub fn new(name: &str, transparent: bool) -> WinResult<Self> {
        let flags = WS_EX_LAYERED
            | WS_EX_TOPMOST
            | WS_EX_NOACTIVATE
            | WS_EX_TOOLWINDOW
            | if transparent { WS_EX_TRANSPARENT } else { 0 };
        Ok(Self {
            window: Native::create(CLASS, name, WS_POPUP, flags, Bounds::default(), null_mut())?,
            canvas: None,
            bounds: Bounds::default(),
        })
    }
    pub fn begin(&mut self, b: Bounds, k: f32, origin: Point) -> WinResult<&mut Canvas> {
        self.bounds = b;
        let c = canvas(&mut self.canvas, b, k)?;
        c.begin(origin);
        Ok(c)
    }
    pub fn show(&mut self, top: bool) -> WinResult<()> {
        let c = self.canvas.as_mut().unwrap();
        c.end()?;
        c.present(self.window.0, self.bounds.left, self.bounds.top, 1.)?;
        display(self.window.0, top);
        Ok(())
    }
    pub fn hide(&self) {
        self.window.hide()
    }
}
struct Plane {
    visual: Surface,
    mask: Surface,
    blur: Option<Backdrop>,
    hit: Vec<Rect>,
    scale: f32,
}
impl Plane {
    fn new(name: &str, comp: Option<&Composition>) -> WinResult<Self> {
        Ok(Self {
            visual: Surface::new(name, true)?,
            mask: Surface::new(&format!("{name} Input"), false)?,
            blur: comp.and_then(|v| Backdrop::new(v).ok()),
            hit: vec![],
            scale: 0.,
        })
    }
    fn hide(&self) {
        self.mask.hide();
        self.visual.hide();
        if let Some(b) = &self.blur {
            b.hide()
        }
    }
    fn input(
        &mut self,
        b: Bounds,
        k: f32,
        hits: Vec<Rect>,
        radius: f32,
        top: bool,
    ) -> WinResult<()> {
        if hits.is_empty() {
            self.mask.hide();
            return Ok(());
        }
        if b != self.mask.bounds || self.scale != k || self.hit != hits {
            let c = self.mask.begin(b, k, Point::default())?;
            for (i, r) in hits.iter().enumerate() {
                c.fill(*r, if i == 0 { radius } else { radius.min(6.) }, 0x02000000)
            }
            self.mask.show(top)?;
            self.scale = k;
            self.hit = hits;
        } else {
            display(self.mask.window.0, top)
        }
        Ok(())
    }
    fn draw(
        &mut self,
        area: Bounds,
        scene: &mut Scene,
        s: &Shared,
        layer: Layer,
        effects: bool,
        top: bool,
    ) -> WinResult<()> {
        let k = scene.scale;
        let d = scene.dock;
        let active = match layer {
            Layer::Header => s.options.menu_bar,
            Layer::Dock => d.reveal.value > 0.,
            Layer::Panel => scene.pane != Pane::None && scene.reveal.value > 0.,
            _ => false,
        };
        if scene.blocked || !active {
            if layer == Layer::Header {
                scene.header_hits.clear()
            } else if layer == Layer::Panel {
                scene.panel_hits.clear()
            }
            self.hide();
            return Ok(());
        }
        let (plate, range, opacity, radius) = match layer {
            Layer::Header => {
                let r = rect(0., 0., d.width, 35.);
                (r, r, 1., 0.)
            }
            Layer::Dock => {
                let r = d.plate();
                let delta = (d.height - r.y + 80.) * (1. - d.reveal.value);
                let x = (r.x - 150.).max(0.);
                (
                    r.offset(0., delta),
                    rect(x, r.y - 90., d.width - 2. * x, d.height - r.y + 90.),
                    d.reveal.value,
                    ui::glass::radius(ui::glass::Kind::Dock, r.h),
                )
            }
            _ => {
                let r = scene.panel_rect(s);
                (r, r.inset(-23.), scene.reveal.value, 28.)
            }
        };
        let b = pixels(area, k, range);
        let origin = local(
            area,
            k,
            POINT {
                x: b.left,
                y: b.top,
            },
        );
        let use_blur = effects && self.blur.is_some() && s.options.finish() != Finish::Solid;
        let c = self.visual.begin(b, k, origin)?;
        scene.draw(c, s, layer, use_blur);
        self.visual.show(top)?;
        let face = pixels(area, k, plate);
        if use_blur {
            if let Some(blur) = self.blur.as_mut()
                && blur
                    .present(
                        self.visual.window.0,
                        face,
                        k,
                        s.options.finish(),
                        layer == Layer::Panel,
                        opacity,
                    )
                    .is_err()
            {
                self.blur = None;
                let c = self.visual.begin(b, k, origin)?;
                scene.draw(c, s, layer, false);
                self.visual.show(top)?;
            }
        } else if let Some(blur) = &self.blur {
            blur.hide()
        }
        let hits = match layer {
            Layer::Header if scene.pass_header => vec![],
            Layer::Header => scene.header_hits.iter().map(|&(r, _)| r).collect(),
            Layer::Dock if d.reveal.goal == 0. || d.reveal.value < 0.65 => vec![],
            Layer::Panel if scene.reveal.goal == 0. || scene.reveal.value < 0.65 => vec![],
            _ => vec![rect(0., 0., plate.w, plate.h)],
        };
        if layer == Layer::Dock
            && !hits.is_empty()
            && let Some(extra) = d.raised_hit()
        {
            let lift = ((d.plate().y - extra.y) * k).ceil() as i32;
            let face = Bounds::new(face.left, face.top - lift, face.w(), face.h() + lift);
            let y = lift as f32 / k;
            return self.input(
                face,
                k,
                vec![
                    hits[0].offset(0., y),
                    extra.offset(-d.plate().x, y - d.plate().y),
                ],
                radius,
                top,
            );
        }
        self.input(face, k, hits, radius, top)
    }
}
struct Desktop {
    header: Plane,
    dock: Plane,
    panel: Plane,
    edges: Option<edges::Edges>,
}
impl Desktop {
    fn hide(&self) {
        self.header.hide();
        self.dock.hide();
        self.panel.hide()
    }
}
struct Preview {
    window: Native,
    buffer: Option<Canvas>,
}
impl Preview {
    fn paint(&mut self, b: Bounds, scene: &mut Scene, s: &Shared) -> WinResult<()> {
        let c = canvas(&mut self.buffer, b, scene.scale)?;
        c.begin(Point::default());
        scene.draw(c, s, Layer::Preview, false);
        c.end()?;
        unsafe {
            let h = self.window.0;
            let dc = GetDC(h);
            if !dc.is_null() {
                c.blit(dc);
                ReleaseDC(h, dc);
            }
        }
        Ok(())
    }
}
pub(super) struct View {
    // Revoke the OLE registration before dropping the destination HWND.
    pub drop_target: Option<files::Registration>,
    desktop: Option<Desktop>,
    preview: Option<Preview>,
    pub screen: Screen,
    pub area: Bounds,
    pub scene: Scene,
    pub dirty: u8,
    pub top: bool,
    pub focus_panel: bool,
    pub trigger: RevealTrigger,
    pub corner: Corner,
    pub edge_ok: bool,
    pub light: Option<Light>,
    pub light_id: u64,
    pub wall_id: u64,
    pub hover_since: u64,
    pub preview_until: u64,
    pub file_target: Option<String>,
}
impl View {
    fn create(
        screen: Screen,
        area: Bounds,
        desktop: Option<Desktop>,
        preview: Option<Preview>,
        s: &Shared,
    ) -> Self {
        let scene = Scene::new(
            area.w(),
            area.h(),
            screen.scale,
            Image::new(1, 1, vec![247, 224, 189, 255]),
            s,
        );
        Self {
            drop_target: None,
            desktop,
            preview,
            screen,
            area,
            scene,
            dirty: ALL,
            top: true,
            focus_panel: false,
            trigger: RevealTrigger::default(),
            corner: Corner::default(),
            edge_ok: true,
            light: None,
            light_id: 0,
            wall_id: 0,
            hover_since: 0,
            preview_until: 0,
            file_target: None,
        }
    }
    pub fn desktop(
        screen: Screen,
        s: &Shared,
        comp: Option<&Composition>,
        isolated: bool,
    ) -> WinResult<Self> {
        let desktop = Desktop {
            header: Plane::new("Cove Header", None)?,
            dock: Plane::new("Cove Dock", comp)?,
            panel: Plane::new("Cove Panel", comp)?,
            edges: if isolated {
                None
            } else {
                Some(edges::Edges::new(CLASS, screen.bounds)?)
            },
        };
        let area = screen.bounds;
        Ok(Self::create(screen, area, Some(desktop), None, s))
    }
    pub fn preview(screen: Screen, s: &Shared, hidden: bool) -> WinResult<Self> {
        let work = screen.work;
        let w = (1220. * screen.scale) as i32;
        let h = (790. * screen.scale) as i32;
        let w = w.min((work.w() - 50).max(320));
        let h = h.min((work.h() - 62).max(240));
        let bounds = if hidden {
            Bounds::new(-29200, -29200, 960, 720)
        } else {
            Bounds::new(
                work.left + (work.w() - w) / 2,
                work.top + (work.h() - h) / 2,
                w,
                h,
            )
        };
        let window = Native::create(
            CLASS,
            "Cove · 窗口预览",
            WS_OVERLAPPEDWINDOW,
            WS_EX_APPWINDOW,
            bounds,
            null_mut(),
        )?;
        let area = client(window.0).unwrap_or(bounds);
        if !hidden {
            unsafe {
                ShowWindow(window.0, SW_SHOWNORMAL);
            }
        }
        Ok(Self::create(
            screen,
            area,
            None,
            Some(Preview {
                window,
                buffer: None,
            }),
            s,
        ))
    }
    pub fn normal(&self) -> bool {
        self.preview.is_some()
    }
    pub fn main(&self) -> HWND {
        if let Some(p) = &self.preview {
            p.window.0
        } else {
            self.desktop.as_ref().unwrap().dock.mask.window.0
        }
    }
    pub fn panel(&self) -> HWND {
        if let Some(d) = &self.desktop {
            d.panel.mask.window.0
        } else {
            self.main()
        }
    }
    pub fn owns(&self, h: HWND) -> bool {
        if self.main() == h {
            return true;
        }
        self.desktop.as_ref().is_some_and(|d| {
            [&d.header, &d.dock, &d.panel]
                .iter()
                .any(|p| p.visual.window.0 == h || p.mask.window.0 == h)
        })
    }
    pub fn point(&self, p: POINT) -> Point {
        local(self.area, self.scene.scale, p)
    }
    pub fn physical(&self, r: Rect) -> Bounds {
        pixels(self.area, self.scene.scale, r)
    }
    pub fn layout(&mut self, s: &Shared, area: Bounds, dpi: f32) {
        let scene = &mut self.scene;
        let k = Scene::fit(area.w(), area.h(), dpi);
        if k != scene.scale || area.w() != self.area.w() || area.h() != self.area.h() {
            scene.scale = k;
            scene.dock.width = area.w() as f32 / k;
            scene.dock.height = area.h() as f32 / k;
            scene.sample();
        }
        scene.dock.layout(s.apps.len(), &s.options);
        if self.preview.is_some() {
            scene.dock.reveal.show(true, false)
        }
        self.area = area;
        self.dirty = ALL;
    }
    pub fn resize(&mut self, s: &Shared) -> bool {
        let Some(p) = &self.preview else { return false };
        if unsafe { IsIconic(p.window.0) } != 0 {
            return false;
        }
        let Some(area) = client(p.window.0) else {
            return false;
        };
        let dpi = unsafe { GetDpiForWindow(p.window.0) } as f32 / 96.;
        let change = area.w() != self.area.w()
            || area.h() != self.area.h()
            || Scene::fit(area.w(), area.h(), dpi) != self.scene.scale;
        if change {
            self.layout(s, area, dpi)
        } else {
            self.area = area
        }
        change
    }
    pub fn edges(&mut self, s: &Shared, hidden: bool, force: bool) {
        if let Some(edges) = self.desktop.as_mut().and_then(|d| d.edges.as_mut()) {
            let (area, ok) = edges.update(&self.screen, &s.options, hidden, force);
            self.edge_ok = ok;
            if area.w() > 0 && area.h() > 0 && area != self.area {
                self.layout(s, area, self.screen.scale)
            }
        }
    }
    pub fn zones(&mut self, s: &Shared) {
        let mut zones = Vec::new();
        let d = self.scene.dock;
        if !self.scene.blocked && d.reveal.goal > 0. && d.reveal.value >= 0.65 {
            for (i, a) in s.apps.iter().take(self.scene.visible_apps(s)).enumerate() {
                if shell::can_start(a, true) {
                    let r = rect(
                        d.center(i + 1) - 32. * d.density,
                        d.plate().y,
                        64. * d.density,
                        d.plate().h,
                    );
                    zones.push(files::Zone {
                        bounds: self.physical(r),
                        app: a.clone(),
                    });
                }
            }
        }
        if let Some(target) = &self.drop_target {
            target.update(zones)
        }
    }
    pub fn hide(&self) {
        if let Some(d) = &self.desktop {
            d.hide()
        }
    }
    pub fn paint(&mut self, s: &Shared, effects: bool) -> WinResult<()> {
        if self.dirty == 0 && !self.top {
            return Ok(());
        }
        if let Some(view) = &mut self.preview {
            if unsafe { IsIconic(view.window.0) } == 0 {
                view.paint(self.area, &mut self.scene, s)?
            }
        } else if let Some(d) = &mut self.desktop {
            if self.scene.blocked {
                d.hide()
            } else {
                for (flag, layer, plane) in [
                    (HEADER, Layer::Header, &mut d.header),
                    (BODY, Layer::Dock, &mut d.dock),
                    (PANEL, Layer::Panel, &mut d.panel),
                ] {
                    if self.dirty & flag != 0 || self.top {
                        plane.draw(self.area, &mut self.scene, s, layer, effects, self.top)?
                    }
                }
            }
        }
        if !self.scene.blocked && self.scene.pane == Pane::None {
            let live = effects
                && self
                    .desktop
                    .as_ref()
                    .is_some_and(|d| d.panel.blur.is_some());
            self.scene.warm(s, live);
        }
        if self.focus_panel {
            let h = self.panel();
            if self.scene.reveal.goal == 0. || self.scene.blocked {
                self.focus_panel = false;
            } else if unsafe { IsWindowVisible(h) } != 0 {
                // During an animated reveal the alpha mask is hidden until
                // the panel is interactive. Focusing it earlier loses Esc.
                self.focus_panel = false;
                unsafe {
                    SetForegroundWindow(h);
                    SetFocus(h);
                }
            }
        }
        self.dirty = 0;
        self.top = false;
        Ok(())
    }
}

impl View {
    pub fn layers_visible(&self) -> [bool; 6] {
        let Some(v) = &self.desktop else {
            return [false; 6];
        };
        [
            &v.header.visual,
            &v.header.mask,
            &v.dock.visual,
            &v.dock.mask,
            &v.panel.visual,
            &v.panel.mask,
        ]
        .map(|s| unsafe { IsWindowVisible(s.window.0) != 0 })
    }
    pub fn mask_pixel(&mut self, p: POINT, layer: Layer) -> Option<u8> {
        let d = self.desktop.as_mut()?;
        let s = match layer {
            Layer::Header => &mut d.header.mask,
            Layer::Dock => &mut d.dock.mask,
            Layer::Panel => &mut d.panel.mask,
            _ => return None,
        };
        if unsafe { IsWindowVisible(s.window.0) } == 0 {
            return None;
        }
        if !s.bounds.contains(p) {
            return None;
        }
        let index = ((p.y - s.bounds.top) * s.bounds.w() + p.x - s.bounds.left) as usize * 4 + 3;
        Some(s.canvas.as_mut()?.pixels()[index])
    }
}
