//! Layout is in DIPs. All interactive hit testing uses the resting grid.
use crate::config::Options;

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Point {
    pub x: f32,
    pub y: f32,
}
impl Point {
    pub const OUT: Self = Self {
        x: -10000.,
        y: -10000.,
    };
}
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Rect {
    pub x: f32,
    pub y: f32,
    pub w: f32,
    pub h: f32,
}
pub const fn rect(x: f32, y: f32, w: f32, h: f32) -> Rect {
    Rect { x, y, w, h }
}
impl Rect {
    pub fn right(self) -> f32 {
        self.x + self.w
    }
    pub fn bottom(self) -> f32 {
        self.y + self.h
    }
    pub fn mid(self) -> Point {
        Point {
            x: self.x + self.w * 0.5,
            y: self.y + self.h * 0.5,
        }
    }
    pub fn offset(self, x: f32, y: f32) -> Self {
        rect(self.x + x, self.y + y, self.w, self.h)
    }
    pub fn inset(self, n: f32) -> Self {
        rect(self.x + n, self.y + n, self.w - n * 2., self.h - n * 2.)
    }
    pub fn contains(self, p: Point) -> bool {
        p.x >= self.x && p.x < self.right() && p.y >= self.y && p.y < self.bottom()
    }
}

#[derive(Clone, Copy, Debug, Default)]
pub struct Spring {
    pub value: f32,
    pub goal: f32,
    velocity: f32,
}
impl Spring {
    pub fn moving(self) -> bool {
        self.value != self.goal || self.velocity != 0.
    }
    pub fn snap(&mut self) {
        self.value = self.goal;
        self.velocity = 0.;
    }
    pub fn step(&mut self, dt: f32, speed: f32, tolerance: f32) {
        if !self.moving() {
            return;
        }
        let d = self.value - self.goal;
        let t = (self.velocity + d * speed) * dt;
        let e = (-speed * dt).exp();
        self.value = self.goal + (d + t) * e;
        self.velocity = (self.velocity - speed * t) * e;
        if (self.value - self.goal).abs() < tolerance && self.velocity.abs() < tolerance * speed {
            self.snap()
        }
    }
}
#[derive(Clone, Copy, Debug, Default)]
pub struct Fade {
    pub value: f32,
    pub goal: f32,
    start: f32,
    elapsed: f32,
    duration: f32,
}
impl Fade {
    pub fn moving(self) -> bool {
        self.value != self.goal
    }
    pub fn show(&mut self, visible: bool, animate: bool) {
        let g = if visible { 1. } else { 0. };
        if self.goal != g {
            self.start = self.value;
            self.goal = g;
            self.elapsed = 0.;
            self.duration = (if visible { 0.195 } else { 0.145 }) * (g - self.value).abs().sqrt();
        }
        if !animate {
            self.value = g;
        }
    }
    pub fn step(&mut self, dt: f32) {
        if !self.moving() {
            return;
        }
        self.elapsed += dt;
        if self.elapsed >= self.duration {
            self.value = self.goal
        } else {
            self.value =
                self.goal + (self.start - self.goal) * (1. - self.elapsed / self.duration).powi(3)
        }
    }
}

#[derive(Clone, Copy, Debug)]
pub struct Dock {
    pub width: f32,
    pub height: f32,
    pub count: usize,
    pub density: f32,
    pub strength: Spring,
    pub focus: Spring,
    pub hover: Option<usize>,
    pub tracking: bool,
    pub reveal: Fade,
    pub keyboard: bool,
}
impl Dock {
    pub fn new(width: f32, height: f32, apps: usize, options: &Options) -> Self {
        let mut reveal = Fade::default();
        reveal.show(!options.desktop || !options.dock_auto_hide, false);
        let mut d = Self {
            width,
            height,
            count: 0,
            density: 1.,
            strength: Spring::default(),
            focus: Spring::default(),
            hover: None,
            tracking: false,
            reveal,
            keyboard: false,
        };
        d.layout(apps, options);
        d
    }
    pub fn layout(&mut self, apps: usize, options: &Options) {
        let limit = (((self.width - 54.) / 0.72 - 56.) / 64.).floor().max(6.) as usize;
        let count = (apps + 3).min(limit);
        let density =
            ((self.width - 54.) / (64. * count as f32 + 56.)).clamp(0.2, options.density());
        if self.count != count || self.density != density {
            self.count = count;
            self.density = density;
            self.leave();
            self.strength.snap();
        }
    }
    pub fn overflow(self, apps: usize) -> bool {
        apps + 3 > self.count
    }
    pub fn settings(self) -> usize {
        self.count - 2
    }
    pub fn plate(self) -> Rect {
        let w = (self.count as f32 * 64. + 56.) * self.density;
        let h = 76. * self.density;
        rect((self.width - w) / 2., self.height - 6. - h, w, h)
    }
    pub fn center(self, i: usize) -> f32 {
        self.width * 0.5
            + ((i as f32 - (self.count - 1) as f32 * 0.5) * 64.
                + if i == 0 {
                    -14.
                } else if i + 1 == self.count {
                    14.
                } else {
                    0.
                })
                * self.density
    }
    fn pitch(self) -> f32 {
        64. * self.density
    }
    pub fn raised_hit(self) -> Option<Rect> {
        // Only the part of the hovered tile above the resting plate needs a
        // second input region. Avoid catching clicks in the transparent shadow.
        if !self.tracking || self.strength.value < 0.01 {
            return None;
        }
        let index = self.hover?;
        let tile = self.tile(index);
        let lift = (self.plate().y - tile.y).ceil();
        (lift > 0.).then(|| {
            rect(
                self.center(index) - self.pitch() * 0.5,
                self.plate().y - lift,
                self.pitch(),
                lift + 8. * self.density,
            )
        })
    }
    pub fn contains(self, p: Point) -> bool {
        self.reveal.goal > 0.
            && self.reveal.value >= 0.65
            && (self.plate().contains(p) || self.raised_hit().is_some_and(|r| r.contains(p)))
    }
    pub fn index(self, p: Point) -> Option<usize> {
        if !self.contains(p) {
            return None;
        }
        (0..self.count).find(|&i| (self.center(i) - p.x).abs() <= self.pitch() * 0.5)
    }
    pub fn track(&mut self, p: Point, zoom: bool) {
        let index = self.index(p);
        if index.is_none()
            && !(zoom
                && self.tracking
                && self.contains(p)
                && p.x >= self.center(0)
                && p.x <= self.center(self.count - 1))
        {
            self.leave();
            return;
        }
        self.aim(index, p.x, zoom, false);
    }
    pub fn aim(&mut self, i: Option<usize>, x: f32, zoom: bool, keyboard: bool) {
        self.tracking = true;
        self.keyboard = keyboard;
        self.hover = i;
        self.focus.goal = x.clamp(self.center(0), self.center(self.count - 1));
        if self.strength.value < 0.01 || !zoom {
            self.focus.snap()
        }
        self.strength.goal = if zoom { 1. } else { 0. };
    }
    pub fn leave(&mut self) {
        self.tracking = false;
        self.keyboard = false;
        self.hover = None;
        self.strength.goal = 0.;
        self.focus.goal = self.focus.value;
        self.focus.snap();
    }
    pub fn moving(self) -> bool {
        self.strength.moving() || self.focus.moving() || self.reveal.moving()
    }
    pub fn advance(&mut self, dt: f32, animate: bool) {
        if animate {
            self.strength
                .step(dt, if self.strength.goal > 0. { 40. } else { 30. }, 0.001);
            self.focus
                .step(dt, if self.keyboard { 58. } else { 132. }, 0.04);
            self.reveal.step(dt)
        } else {
            self.strength.snap();
            self.focus.snap();
            self.reveal.value = self.reveal.goal;
        }
    }
    // Adjacent tiles share the same displaced boundary, even during a fast reversal.
    pub fn tile(self, i: usize) -> Rect {
        let x = self.center(i);
        let p = self.pitch();
        let warp = |a: f32| {
            let d = a - self.focus.value;
            a + 0.4 * self.strength.value * d * (-0.5 * (d / p).powi(2)).exp()
        };
        let (l, r) = (warp(x - p / 2.), warp(x + p / 2.));
        let factor = ((r - l) / p).max(0.91);
        let s = 49. * self.density * factor;
        rect(
            (l + r - s) * 0.5,
            self.plate().mid().y
                - 1.2 * self.density
                - s * 0.5
                - 46. * self.density * (factor - 1.).max(0.),
            s,
            s,
        )
    }
}

#[derive(Default)]
pub struct RevealTrigger {
    enter: Option<u64>,
    until: u64,
}
impl RevealTrigger {
    pub fn visible(
        &mut self,
        now: u64,
        auto: bool,
        blocked: bool,
        hold: bool,
        p: Point,
        dock: Dock,
    ) -> bool {
        if blocked || !auto {
            *self = Self::default();
            return !blocked;
        }
        let plate = dock.plate();
        let inside = rect(0., 0., dock.width, dock.height).contains(p);
        let edge = inside && p.y >= dock.height - 5.;
        if edge {
            self.enter.get_or_insert(now);
        } else {
            self.enter = None;
        }
        let near =
            inside && p.x >= plate.x - 12. && p.x < plate.right() + 12. && p.y >= plate.y - 42.;
        if hold || self.enter.is_some_and(|t| now - t >= 90) || now < self.until && (near || edge) {
            self.until = now + 390;
        }
        now < self.until
    }
}

#[derive(Default)]
pub struct Corner {
    enter: Option<u64>,
    last: u64,
    latched: bool,
}
impl Corner {
    pub fn sample(&mut self, now: u64, width: f32, p: Point, blocked: bool) -> bool {
        let target = rect(width - 8., 0., 8., 8.);
        if self.latched && target.inset(-8.).contains(p) {
            return false;
        }
        if !target.contains(p) {
            *self = Self::default();
            return false;
        }
        if now - self.last > 220 {
            self.enter = None;
        }
        self.last = now;
        let enter = *self.enter.get_or_insert(now);
        if blocked {
            self.latched = true;
        }
        if self.latched || now - enter < 300 {
            return false;
        }
        self.latched = true;
        true
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn grid_stays_fixed_and_no_overlap() {
        for w in [600., 1280., 1920., 3440.] {
            let mut d = Dock::new(w, 800., 22, &Options::default());
            for n in 0..100 {
                let p = Point {
                    x: w * n as f32 / 100.,
                    y: 760.,
                };
                let before = d.index(p);
                d.track(p, true);
                d.advance(0.016, false);
                assert_eq!(before, d.index(p));
                for i in 1..d.count {
                    assert!(d.tile(i - 1).right() <= d.tile(i).x)
                }
            }
        }
    }
    #[test]
    fn fade_can_reverse() {
        let mut f = Fade::default();
        f.show(true, true);
        f.step(0.05);
        let mid = f.value;
        f.show(false, true);
        assert_eq!(f.value, mid);
        f.step(0.15);
        assert_eq!(f.value, 0.);
    }
    #[test]
    fn blocked_dwell_cannot_reactivate() {
        let mut corner = Corner::default();
        let p = Point { x: 999., y: 1. };
        for t in (0..1000).step_by(50) {
            assert!(!corner.sample(t, 1000., p, t == 100))
        }
        corner.sample(1100, 1000., Point::OUT, false);
        for t in (1200..1500).step_by(100) {
            assert!(!corner.sample(t, 1000., p, false))
        }
        assert!(corner.sample(1500, 1000., p, false));
        let mut trigger = RevealTrigger::default();
        let d = Dock::new(1000., 900., 3, &Options::default());
        let p = Point { x: 500., y: 899. };
        assert!(!trigger.visible(0, true, false, false, p, d));
        assert!(trigger.visible(100, true, false, false, p, d));
        assert!(!trigger.visible(120, true, true, true, p, d));
        assert!(!trigger.visible(150, true, false, false, p, d));
    }
}
