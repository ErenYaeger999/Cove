//! The same optical profile is used for desktop illumination and preview refraction.
//! Desktop pixels stay inside the Windows compositor. Only the local preview wallpaper
//! is sampled on the CPU, once per plate, layout or wallpaper change.
use super::canvas::*;
use crate::{
    config::Finish,
    motion::{Point, Rect, rect},
    os::image::Image,
};
use std::sync::Arc;

#[derive(Clone, Copy, PartialEq, Debug)]
pub enum Kind {
    Dock,
    Panel,
}
#[derive(Clone, Copy, Debug, PartialEq)]
struct Key {
    w: u32,
    h: u32,
    x: i32,
    y: i32,
    k: f32,
    finish: Finish,
    kind: Kind,
    blur: bool,
}
#[derive(Clone)]
pub struct Recipe {
    key: Key,
    wall: Option<Image>,
}
impl PartialEq for Recipe {
    fn eq(&self, rhs: &Self) -> bool {
        self.key == rhs.key
            && match (&self.wall, &rhs.wall) {
                (Some(a), Some(b)) => Arc::ptr_eq(&a.data, &b.data),
                (None, None) => true,
                _ => false,
            }
    }
}
impl Recipe {
    pub fn new(
        k: f32,
        r: Rect,
        kind: Kind,
        finish: Finish,
        wall: Option<&Image>,
        native: bool,
    ) -> Self {
        let wall = wall.filter(|_| finish != Finish::Solid);
        let key = Key {
            w: (r.w * k).round().max(1.) as u32,
            h: (r.h * k).round().max(1.) as u32,
            x: if wall.is_some() {
                (r.x * k).round() as i32
            } else {
                0
            },
            y: if wall.is_some() {
                (r.y * k).round() as i32
            } else {
                0
            },
            k,
            finish,
            kind,
            blur: native,
        };
        Self {
            key,
            wall: wall.cloned(),
        }
    }
    pub(crate) fn texture(&self) -> Image {
        build(self.key, self.wall.as_ref())
    }
    fn prepare(self) -> Material {
        let texture = self.texture();
        Material {
            recipe: self,
            texture,
        }
    }
}
struct Material {
    recipe: Recipe,
    texture: Image,
}
use std::collections::VecDeque;
use std::sync::{OnceLock, mpsc};
struct Batch {
    recipes: Vec<Recipe>,
    result: mpsc::Sender<Material>,
    cancel: std::sync::Weak<()>,
}
struct Warming {
    requests: [Recipe; 2],
    rx: mpsc::Receiver<Material>,
    _active: Arc<()>,
}
#[derive(Default)]
pub struct Glass {
    dock: Option<Material>,
    panels: VecDeque<Material>,
    warm: Option<Warming>,
}
pub const MARGIN: f32 = 22.;
pub const LIGHT_REACH: f32 = 106.;
pub fn radius(kind: Kind, h: f32) -> f32 {
    match kind {
        Kind::Dock => h * 0.405,
        Kind::Panel => 28.,
    }
}
fn gaussian(x: f32) -> f32 {
    (-x * x).exp()
}
fn mix(a: f32, b: f32, t: f32) -> f32 {
    a + (b - a) * t
}
fn smooth(t: f32) -> f32 {
    t * t * (3. - 2. * t)
}
fn noise(x: i32, y: i32) -> f32 {
    // Interleaved gradient noise, locked to the glass. No temporal shimmer.
    (52.98292 * (0.06711056 * x as f32 + 0.00583715 * y as f32).fract()).fract() - 0.5
}
fn edge(x: f32, y: f32, w: f32, h: f32, r: f32) -> (f32, f32, f32) {
    let (x, y) = (x - w * 0.5, y - h * 0.5);
    let (u, v) = (x.abs() - w * 0.5 + r, y.abs() - h * 0.5 + r);
    let (a, b) = (u.max(0.), v.max(0.));
    let l = (a * a + b * b).sqrt();
    let inside = r - l - u.max(v).min(0.);
    let (nx, ny) = if l > 0.0001 {
        (a / l, b / l)
    } else if u > v {
        (1., 0.)
    } else {
        (0., 1.)
    };
    (inside, nx * x.signum(), ny * y.signum())
}
#[derive(Clone, Copy, Default)]
struct Pixel {
    b: f32,
    g: f32,
    r: f32,
    a: f32,
}
impl Pixel {
    fn over(&mut self, r: f32, g: f32, b: f32, opacity: f32) {
        let a = opacity.clamp(0., 1.);
        self.r = mix(self.r, r, a);
        self.g = mix(self.g, g, a);
        self.b = mix(self.b, b, a);
        self.a = mix(self.a, 1., a);
    }
    fn white(&mut self, a: f32) {
        self.over(255., 255., 255., a)
    }
    fn write(self, p: &mut [u8]) {
        p[0] = self.b.round() as u8;
        p[1] = self.g.round() as u8;
        p[2] = self.r.round() as u8;
        p[3] = (self.a * 255.).round() as u8;
    }
}

// Integral image for the small rectangle behind the glass, not the whole display.
struct Blur {
    stride: usize,
    area: Vec<[u32; 3]>,
    x: i32,
    y: i32,
    w: i32,
    h: i32,
}
impl Blur {
    fn new(img: &Image, key: Key) -> Self {
        let (x, y, w, h) = (key.x - 48, key.y - 48, key.w as i32 + 96, key.h as i32 + 96);
        let stride = w as usize + 1;
        let mut area = vec![[0u32; 3]; stride * (h as usize + 1)];
        for row in 0..h {
            let mut sum = [0u32; 3];
            for col in 0..w {
                let p = img.pixel(x + col, y + row);
                let i = (row as usize + 1) * stride + col as usize + 1;
                for c in 0..3 {
                    sum[c] += p[c] as u32;
                    area[i][c] = area[i - stride][c] + sum[c];
                }
            }
        }
        Self {
            stride,
            area,
            x,
            y,
            w,
            h,
        }
    }
    fn sample(&self, x: i32, y: i32, r: i32) -> [f32; 3] {
        let (x, y) = (x - self.x, y - self.y);
        let (l, t, rr, b) = (
            (x - r).clamp(0, self.w - 1),
            (y - r).clamp(0, self.h - 1),
            (x + r + 1).clamp(1, self.w),
            (y + r + 1).clamp(1, self.h),
        );
        let index = |x: i32, y: i32| self.area[y as usize * self.stride + x as usize];
        let (a, d, e, f) = (index(l, t), index(rr, b), index(l, b), index(rr, t));
        std::array::from_fn(|i| {
            ((d[i] - e[i]) - (f[i] - a[i])) as f32 / ((rr - l) * (b - t)) as f32
        })
    }
}
fn build(key: Key, wall: Option<&Image>) -> Image {
    let k = key.k;
    let pad = (MARGIN * k).ceil() as i32;
    let (w, h) = (key.w as f32 / k, key.h as f32 / k);
    let (tw, th) = (key.w + 2 * pad as u32, key.h + 2 * pad as u32);
    let mut data = vec![0; (tw * th * 4) as usize];
    let r = radius(key.kind, h);
    let popup = key.kind == Kind::Panel;
    let liquid = key.finish == Finish::Liquid;
    let solid = key.finish == Finish::Solid;
    let bevel = if popup { 13.5 } else { 9.5 };
    let bg = wall.filter(|_| !solid).map(|img| Blur::new(img, key));
    // The long broad highlight is separable. Evaluate it once per column,
    // and the top/bottom tint once per scanline. Avoid evaluating a Gaussian
    // for every pixel of the interior of a large settings sheet.
    let columns = (-pad..key.w as i32 + pad)
        .map(|x| {
            let px = (x as f32 + 0.5) / k;
            let u = px / w;
            let sky = gaussian((u - 0.16) / 0.24);
            let bounce = gaussian((u - 0.87) / 0.19);
            (x, px, sky, bounce)
        })
        .collect::<Vec<_>>();
    for y in -pad..key.h as i32 + pad {
        let py = (y as f32 + 0.5) / k;
        let vertical = (py / h).clamp(0., 1.);
        let top = (1. - vertical).powi(3);
        let bottom = vertical.powi(4);
        for &(x, px, sky, bounce) in &columns {
            let (d, nx, ny) = edge(px, py, w, h, r);
            let coverage = (d * k + 0.5).clamp(0., 1.);
            let mut p = Pixel::default();
            if coverage < 1. {
                let depth = (d + ny * 4.2).min(0.);
                let cast = if liquid {
                    0.12 * gaussian(depth / 10.) + 0.18 * gaussian((d + ny * 1.1).min(0.) / 1.55)
                } else {
                    0.145 * gaussian(depth / 9.) + 0.145 * gaussian((d + ny * 1.7).min(0.) / 2.3)
                };
                p.over(10., 23., 59., cast * (1. - coverage));
            }
            if coverage > 0. {
                let mut body = Pixel::default();
                let t = (d / bevel).clamp(0., 1.);
                let light = -0.56 * nx - 0.83 * ny;
                if let (Some(map), Some(img)) = (&bg, wall) {
                    // A rounded shoulder with zero slope where it joins the flat centre.
                    let bend = if liquid {
                        (1. - t).powi(2) * (1. + 0.9 * t) * bevel * 1.48 * k
                    } else {
                        0.
                    };
                    let sx = (x + key.x) as f32 - nx * bend;
                    let sy = (y + key.y) as f32 - ny * bend;
                    let blur = if liquid {
                        mix(1., if popup { 14. } else { 8. }, smooth(t))
                    } else {
                        17.
                    };
                    let sample = map.sample(
                        sx.round() as i32,
                        sy.round() as i32,
                        (k * blur).round().max(1.) as i32,
                    );
                    let amount = if liquid { 0.67 * (1. - t).powi(2) } else { 0. };
                    let dispersion = 0.92 * (1. - t) * k;
                    let sharp = |j: usize| {
                        let o = (j as f32 - 1.) * dispersion;
                        img.pixel((sx + nx * o).round() as i32, (sy + ny * o).round() as i32)[j]
                            as f32
                    };
                    let mean = 0.2126 * sample[2] + 0.7152 * sample[1] + 0.0722 * sample[0];
                    let tint = |j: usize| {
                        // Only the rim needs the three offset samples.
                        let value = if amount > 0. {
                            mix(sample[j], sharp(j), amount)
                        } else {
                            sample[j]
                        };
                        mix(mean, value, 1.10).clamp(0., 255.)
                    };
                    body.over(tint(2), tint(1), tint(0), 1.);
                }
                let live = key.blur || bg.is_some();
                let tint = match (key.finish, popup, live) {
                    (Finish::Solid, _, _) => 1.,
                    (Finish::Frost, true, true) => 0.77,
                    (Finish::Frost, false, true) => 0.57,
                    (Finish::Frost, true, false) => 0.94,
                    (Finish::Frost, false, false) => 0.84,
                    (Finish::Liquid, true, true) => mix(0.13, 0.55, smooth(t)),
                    (Finish::Liquid, false, true) => mix(0.035, 0.085, smooth(t)),
                    (Finish::Liquid, true, false) => 0.91,
                    (Finish::Liquid, false, false) => 0.68,
                };
                let grain = noise(x + pad, y + pad) * if liquid { 1.6 } else { 3.4 };
                body.over(238. + grain, 243. + grain, 253. + grain, tint);
                if liquid {
                    body.white(top * (0.045 + 0.09 * sky) + 0.014 * sky);
                    body.over(55., 71., 109., 0.046 * bottom);
                } else if !solid {
                    body.white(0.105 * top + 0.037 * sky);
                    body.over(67., 95., 166., 0.055 * bottom);
                }
                if liquid && t < 1. {
                    let front = light.max(0.);
                    let back = (-light).max(0.);
                    let corner = 2. * (nx * ny).abs();
                    // Reflection is strongest at grazing angles. Vary the two
                    // lights along the edge so the centre doesn't get a white frame.
                    let key_light = front * (0.41 + 0.59 * sky);
                    let reflected = back * (0.36 + 0.64 * bounce);
                    body.over(
                        17.,
                        26.,
                        55.,
                        (0.09 + 0.12 * back + 0.08 * corner) * gaussian((d - 2.15) / 1.4),
                    );
                    // The focused light on the inside of the lower shoulder
                    // opposes the bright top highlight. Keep the midsection clear.
                    let focus = gaussian((t - (0.46 - 0.10 * back)) / 0.225);
                    body.over(
                        202.,
                        235.,
                        255.,
                        (0.035 + 0.16 * reflected + 0.15 * corner) * focus,
                    );
                    body.white((0.045 * key_light + 0.13 * reflected + 0.18 * corner) * focus);
                    body.white(
                        (0.14 + 0.68 * key_light + 0.32 * reflected + 0.23 * corner)
                            * gaussian((d - 0.88) / 0.66),
                    );
                    body.over(20., 32., 66., 0.24 * gaussian(d / 0.39));
                } else if d < 1.4 {
                    body.white((0.32 + 0.19 * light) * gaussian((d - 0.65) / 0.64));
                }
                p.a += coverage * body.a;
                p.r += coverage * body.r;
                p.g += coverage * body.g;
                p.b += coverage * body.b;
            }
            let i = ((y + pad) as usize * tw as usize + (x + pad) as usize) * 4;
            p.write(&mut data[i..i + 4]);
        }
    }
    Image::new(tw, th, data)
}

impl Glass {
    // Prepare the two most common sheets after the first frame. A new wallpaper
    // or geometry drops the receiver, so obsolete work can never replace a newer
    // texture. Only CPU pixel data crosses the worker boundary.
    pub fn warm(&mut self, requests: [Recipe; 2]) {
        if self.warm.as_ref().is_some_and(|w| w.requests == requests) {
            return;
        }
        self.panels.retain(|m| requests.contains(&m.recipe));
        let recipes = requests
            .iter()
            .filter(|r| !self.panels.iter().any(|m| m.recipe == **r))
            .cloned()
            .collect::<Vec<_>>();
        let (result, rx) = mpsc::channel();
        let active = Arc::new(());
        if !recipes.is_empty() {
            static PREPARE: OnceLock<mpsc::Sender<Batch>> = OnceLock::new();
            let worker = PREPARE.get_or_init(|| {
                let (tx, rx) = mpsc::channel::<Batch>();
                std::thread::spawn(move || {
                    for batch in rx {
                        for recipe in batch.recipes {
                            if batch.cancel.strong_count() == 0
                                || batch.result.send(recipe.prepare()).is_err()
                            {
                                break;
                            }
                        }
                    }
                });
                tx
            });
            let _ = worker.send(Batch {
                recipes,
                result,
                cancel: Arc::downgrade(&active),
            });
        }
        self.warm = Some(Warming {
            requests,
            rx,
            _active: active,
        });
    }
    pub fn plate(&mut self, c: &Canvas, r: Rect, recipe: Recipe) {
        let k = c.scale;
        let img = match recipe.key.kind {
            Kind::Dock => {
                if self.dock.as_ref().is_none_or(|m| m.recipe != recipe) {
                    self.dock = Some(recipe.prepare())
                }
                &self.dock.as_ref().unwrap().texture
            }
            Kind::Panel => {
                if let Some(w) = &self.warm {
                    for m in w.rx.try_iter() {
                        if !self.panels.iter().any(|cached| cached.recipe == m.recipe) {
                            self.panels.push_back(m)
                        }
                    }
                }
                let index = self
                    .panels
                    .iter()
                    .position(|m| m.recipe == recipe)
                    .unwrap_or_else(|| {
                        // Keep settings and controls hot, plus the most recent transient sheet.
                        if self.panels.len() >= 3 {
                            let i = self
                                .panels
                                .iter()
                                .position(|m| {
                                    self.warm
                                        .as_ref()
                                        .is_none_or(|w| !w.requests.contains(&m.recipe))
                                })
                                .unwrap_or(0);
                            self.panels.remove(i);
                        }
                        self.panels.push_back(recipe.prepare());
                        self.panels.len() - 1
                    });
                &self.panels[index].texture
            }
        };
        let pad = (MARGIN * k).ceil() / k;
        c.image(
            img,
            rect(
                (r.x * k).round() / k - pad,
                (r.y * k).round() / k - pad,
                img.width as f32 / k,
                img.height as f32 / k,
            ),
            1.,
        );
    }
}
pub fn glint(c: &Canvas, r: Rect, radius: f32, p: Point) {
    let span = (r.w * 0.31).clamp(46., LIGHT_REACH);
    if !r.inset(-span.max(64.)).contains(p) {
        return;
    }
    let (d, _, _) = edge(p.x - r.x, p.y - r.y, r.w, r.h, radius);
    if d.abs() < span.max(64.) {
        c.rim_light(r, radius, p, span)
    }
}
pub fn inset(c: &Canvas, r: Rect, rad: f32, liquid: bool, hover: bool) {
    let opacity = if hover {
        174
    } else if liquid {
        105
    } else {
        134
    };
    c.vertical(
        r,
        rad,
        alpha(WHITE, opacity),
        alpha(0xffe4eeff, opacity - 23),
    );
    c.border(r.inset(0.45), rad, 0.9, alpha(0xff183357, 38));
    c.gradient(
        r.inset(0.8),
        rad - 0.8,
        (r.x, r.y),
        (r.x, r.y + 7.),
        &[
            (0., alpha(WHITE, 145)),
            (0.50, alpha(WHITE, 12)),
            (1., alpha(WHITE, 0)),
        ],
    );
    if liquid {
        c.border(r.inset(1.4), rad - 1.4, 1.0, alpha(WHITE, 72));
        c.border(r.inset(2.75), rad - 2.75, 1.5, alpha(0xff7794c8, 24));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn pointer_light_tracks_the_corner_and_leaves_the_rest_clear() {
        let _com = crate::os::Apartment::init(true).unwrap();
        let mut canvas = Canvas::new(400, 120, 1.).unwrap();
        let area = rect(20., 20., 360., 76.);
        let mut paint = |point: Point| {
            canvas.begin(Point::default());
            glint(&canvas, area, 28., point);
            canvas.end().unwrap();
            canvas.snapshot()
        };
        let left = paint(Point { x: 29., y: 29. });
        assert!(left.pixel(28, 28)[3] > 90);
        assert!(left.pixel(20, 48)[3] > 60);
        assert!(left.pixel(48, 20)[3] > 60);
        assert_eq!(left.pixel(20, 20), [0; 4]);
        assert_eq!(left.pixel(48, 48), [0; 4]);
        assert_eq!(left.pixel(370, 28), [0; 4]);
        let right = paint(Point { x: 371., y: 29. });
        assert_eq!(right.pixel(28, 28), [0; 4]);
        assert!(right.pixel(371, 28)[3] > 90);
        assert!(paint(Point::OUT).data.iter().all(|b| *b == 0));
    }

    #[test]
    fn keep_text_panels_and_the_effects_fallback_legible() {
        let center = |kind, finish, native| {
            let r = rect(0., 0., 164., 76.);
            let img = Recipe::new(1.25, r, kind, finish, None, native).texture();
            img.pixel(img.width as i32 / 2, img.height as i32 / 2)[3]
        };
        assert!(center(Kind::Dock, Finish::Liquid, true) < 40);
        assert!(center(Kind::Panel, Finish::Liquid, true) > 132);
        assert!(center(Kind::Dock, Finish::Liquid, false) > 170);
        assert!(center(Kind::Panel, Finish::Liquid, false) > 230);
        assert_eq!(center(Kind::Panel, Finish::Solid, true), 255);
    }

    #[test]
    fn premultiplied_even_at_corners() {
        for k in [1., 1.25, 1.5, 2.] {
            let img = build(
                Key {
                    w: (320. * k) as u32,
                    h: (76. * k) as u32,
                    x: 0,
                    y: 0,
                    k,
                    kind: Kind::Dock,
                    finish: Finish::Liquid,
                    blur: true,
                },
                None,
            );
            assert!(
                img.data
                    .as_chunks::<4>()
                    .0
                    .iter()
                    .all(|p| p[0] <= p[3] && p[1] <= p[3] && p[2] <= p[3])
            );
            assert_eq!(img.pixel(0, 0), [0; 4]);
            let mid = img.width as i32 / 2;
            assert!(
                img.pixel(mid, (23. * k) as i32)[3] > img.pixel(mid, img.height as i32 / 2)[3] + 50
            );
        }
    }
}
