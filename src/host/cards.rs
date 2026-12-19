//! The card holds no screenshots. DWM owns and updates the live destinations.
use super::*;
struct Thumbnail(isize);
impl Drop for Thumbnail {
    fn drop(&mut self) {
        unsafe {
            DwmUnregisterThumbnail(self.0);
        }
    }
}
impl Thumbnail {
    fn attach(hwnd: HWND, w: &Window, b: Bounds) -> Option<Self> {
        if !shell::matches_window(w) {
            return None;
        }
        unsafe {
            let mut id = 0;
            if DwmRegisterThumbnail(hwnd, w.hwnd as HWND, &mut id) < 0 {
                return None;
            }
            let handle = Self(id);
            let mut size = SIZE::default();
            if DwmQueryThumbnailSourceSize(id, &mut size) < 0 || size.cx <= 0 || size.cy <= 0 {
                return None;
            }
            let scale = (b.w() as f32 / size.cx as f32).min(b.h() as f32 / size.cy as f32);
            let (width, height) = (
                (size.cx as f32 * scale) as i32,
                (size.cy as f32 * scale) as i32,
            );
            let dest = Bounds::new(
                b.left + (b.w() - width) / 2,
                b.top + (b.h() - height) / 2,
                width,
                height,
            );
            let props = DWM_THUMBNAIL_PROPERTIES {
                dwFlags: DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY,
                rcDestination: dest.into(),
                fVisible: 1,
                opacity: 255,
                ..Default::default()
            };
            if DwmUpdateThumbnailProperties(id, &props) < 0 {
                return None;
            }
            Some(handle)
        }
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq, Default)]
pub enum Hit {
    #[default]
    None,
    Select(usize),
    Close(usize),
    Step(i32),
}
pub struct Cards {
    thumbs: Vec<Option<Thumbnail>>,
    pub window: Native,
    pub bounds: Bounds,
    pub app: App,
    pub view: usize,
    c: Canvas,
    offset: usize,
    capacity: usize,
    count: usize,
    side: f32,
    w: f32,
    h: f32,
    hot: Hit,
    pub pressed: Hit,
    pub pinned: bool,
}
impl Cards {
    pub fn new(view: usize, v: &View, index: usize, s: &Shared, pinned: bool) -> WinResult<Self> {
        let app = s.apps[index].clone();
        let count = if app.group() {
            app.members.len()
        } else {
            app.windows.len()
        };
        let (w, h, limit) = if app.group() {
            (114., 112., 7)
        } else {
            (194., 142., 5)
        };
        let k = v.scene.scale;
        let capacity = (((v.area.w() as f32 / k - 76.) / w).floor() as usize)
            .clamp(1, limit)
            .min(count);
        let side = if count > capacity { 27. } else { 6. };
        let width = w * capacity as f32 + side * 2.;
        let anchor = v.scene.dock.center((index + 1).min(v.scene.dock.count - 2));
        let x = (anchor - width / 2.).clamp(0., (v.scene.dock.width - width).max(0.));
        let b = v.physical(rect(
            x,
            v.scene.dock.plate().y - 38. - h - 12.,
            width,
            h + 12.,
        ));
        let window = Native::create(
            CLASS,
            "Cove · 窗口预览卡片",
            WS_POPUP,
            WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
            b,
            null_mut(),
        )?;
        let c = Canvas::new(b.w(), b.h(), k)?;
        unsafe {
            let corner = (k * 34.).round() as i32;
            let rgn = CreateRoundRectRgn(0, 0, b.w() + 1, b.h() + 1, corner, corner);
            if !rgn.is_null() && SetWindowRgn(window.0, rgn, 0) == 0 {
                DeleteObject(rgn);
            }
        }
        let mut this = Self {
            app,
            view,
            window,
            bounds: b,
            c,
            thumbs: vec![],
            offset: 0,
            capacity,
            count,
            side,
            w,
            h,
            hot: Hit::None,
            pressed: Hit::None,
            pinned,
        };
        this.attach();
        display(this.window.0, true);
        this.paint(s)?;
        Ok(this)
    }
    fn card(&self, i: usize) -> Rect {
        rect(self.side + i as f32 * self.w, 6., self.w, self.h)
    }
    fn close(&self, i: usize) -> Rect {
        let c = self.card(i);
        rect(c.right() - 36., c.y + 4., 29., 25.)
    }
    fn content(&self, i: usize) -> Rect {
        let c = self.card(i);
        rect(
            c.x + 9.,
            c.y + if self.app.group() { 9. } else { 33. },
            c.w - 18.,
            c.h - 42.,
        )
    }
    fn attach(&mut self) {
        self.thumbs.clear();
        if self.app.group() {
            return;
        }
        for i in 0..self.capacity {
            let w = &self.app.windows[i + self.offset];
            let b = pixels(Bounds::default(), self.c.scale, self.content(i));
            self.thumbs.push(Thumbnail::attach(self.window.0, w, b))
        }
    }
    pub fn step(&mut self, dir: i32, s: &Shared) {
        let offset = (self.offset as i32 + dir * self.capacity as i32)
            .clamp(0, (self.count - self.capacity) as i32) as usize;
        if offset != self.offset {
            self.offset = offset;
            self.hot = Hit::None;
            self.pressed = Hit::None;
            self.attach();
            let _ = self.paint(s);
        }
    }
    pub fn hit(&self, p: POINT) -> Hit {
        if !self.bounds.contains(p) {
            return Hit::None;
        }
        let p = local(self.bounds, self.c.scale, p);
        if p.x < self.side && self.offset > 0 {
            return Hit::Step(-1);
        }
        if p.x >= self.side + self.w * self.capacity as f32
            && self.offset + self.capacity < self.count
        {
            return Hit::Step(1);
        }
        for i in 0..self.capacity {
            if self.card(i).contains(p) {
                return if !self.app.group() && self.close(i).contains(p) {
                    Hit::Close(i + self.offset)
                } else {
                    Hit::Select(i + self.offset)
                };
            }
        }
        Hit::None
    }
    pub fn hover(&mut self, p: POINT, s: &Shared) {
        let h = self.hit(p);
        if self.hot != h {
            self.hot = h;
            let _ = self.paint(s);
        }
    }
    pub fn paint(&mut self, s: &Shared) -> WinResult<()> {
        self.c.begin(Point::default());
        let c = &self.c;
        let width = self.w * self.capacity as f32 + 2. * self.side;
        c.vertical(
            rect(0., 0., width, self.h + 12.),
            0.,
            0xff29334b,
            0xff182138,
        );
        c.border(
            rect(0.6, 0.6, width - 1.2, self.h + 10.8),
            17.,
            1.,
            alpha(WHITE, 64),
        );
        for i in 0..self.capacity {
            let index = self.offset + i;
            let card = self.card(i);
            let area = self.content(i);
            let hover = self.hot == Hit::Select(index) || self.hot == Hit::Close(index);
            c.fill(
                card.inset(1.5),
                12.,
                alpha(WHITE, if hover { 42 } else { 13 }),
            );
            if self.app.group() {
                let member = &self.app.members[index];
                ui::bars::app_art(
                    c,
                    s,
                    member,
                    rect(area.mid().x - 31., area.mid().y - 31., 62., 62.),
                );
                c.center(
                    &member.name,
                    rect(card.x + 5., card.bottom() - 31., card.w - 10., 23.),
                    13.,
                    WHITE,
                );
            } else {
                let title = &self.app.windows[index].title;
                c.label(
                    if title.is_empty() {
                        &self.app.name
                    } else {
                        title
                    },
                    rect(card.x + 10., card.y + 2., card.w - 49., 29.),
                    13.,
                    WHITE,
                );
                let cross = self.close(i);
                if self.hot == Hit::Close(index) {
                    c.fill(cross, 7., 0xffe3414c)
                }
                c.symbol('\u{e711}', cross.mid().x, cross.mid().y, 11., WHITE);
                c.fill(area, 8., 0xff101829);
                if self.thumbs.get(i).is_none_or(Option::is_none) {
                    ui::bars::app_art(
                        c,
                        s,
                        &self.app,
                        rect(area.mid().x - 26., area.mid().y - 26., 52., 52.),
                    )
                }
            }
        }
        if self.capacity < self.count {
            for (x, arrow, on) in [
                (self.side * 0.5, '\u{e76b}', self.offset > 0),
                (
                    width - self.side * 0.5,
                    '\u{e76c}',
                    self.offset + self.capacity < self.count,
                ),
            ] {
                c.symbol(
                    arrow,
                    x,
                    self.h * 0.5 + 6.,
                    13.,
                    if on { WHITE } else { alpha(WHITE, 53) },
                )
            }
        }
        self.c.end()?;
        unsafe {
            let dc = GetDC(self.window.0);
            if !dc.is_null() {
                self.c.blit(dc);
                ReleaseDC(self.window.0, dc);
            }
        }
        Ok(())
    }
}
pub fn tooltip(v: &View, p: POINT, text: &str) -> WinResult<Surface> {
    let mut tip = Surface::new("Cove · 提示", true)?;
    let k = v.scene.scale;
    let measure = Canvas::new(1, 1, k)?;
    let w = (measure.measure(text, 13., Face::Regular) + 28.)
        .min(430.)
        .min(v.scene.dock.width - 16.);
    let p = v.point(p);
    let x = (p.x - w * 0.5).clamp(8., v.scene.dock.width - w - 8.);
    let y = (p.y + 23.).min(v.scene.dock.height - 38.);
    let b = v.physical(rect(x, y, w, 32.));
    let c = tip.begin(b, k, Point::default())?;
    c.fill(rect(0., 0., w, 32.), 11., alpha(0xff121c30, 244));
    c.center(text, rect(9., 0., w - 18., 32.), 13., WHITE);
    tip.show(true)?;
    Ok(tip)
}
