//! A small Direct2D / DirectWrite surface backed by a top-down premultiplied DIB.
//! Desktop surfaces cover individual bars or panels, never a monitor-sized back buffer.
use crate::{
    motion::{Point, Rect, rect},
    os::image::Image,
};
use std::{
    cell::{Cell, OnceCell, RefCell},
    collections::HashMap,
    io,
    mem::size_of,
    path::Path,
    ptr::null_mut,
    sync::Arc,
};
use windows::{
    Win32::{
        Foundation::{E_INVALIDARG, RECT},
        Graphics::{
            Direct2D::{Common::*, *},
            DirectWrite::*,
            Dxgi::Common::DXGI_FORMAT_B8G8R8A8_UNORM,
            Gdi::HDC as WinDC,
        },
    },
    core::{Error, Result, w},
};
use windows_numerics::{Matrix3x2, Vector2};
use windows_sys::Win32::{
    Foundation::{HWND, POINT, SIZE},
    Graphics::Gdi::*,
    UI::WindowsAndMessaging::{ULW_ALPHA, UpdateLayeredWindow},
};

pub type Color = u32;
pub const INK: Color = 0xff10192d;
pub const MUTED: Color = 0xff243149;
pub const BLUE: Color = 0xff125bdc;
pub const WHITE: Color = 0xffffffff;
pub const fn alpha(rgb: Color, a: u8) -> Color {
    (rgb & 0xffffff) | ((a as u32) << 24)
}
fn color(c: Color, opacity: f32) -> D2D1_COLOR_F {
    D2D1_COLOR_F {
        r: ((c >> 16) & 255) as f32 / 255.,
        g: ((c >> 8) & 255) as f32 / 255.,
        b: (c & 255) as f32 / 255.,
        a: (c >> 24) as f32 / 255. * opacity,
    }
}
const FORMAT: D2D1_PIXEL_FORMAT = D2D1_PIXEL_FORMAT {
    format: DXGI_FORMAT_B8G8R8A8_UNORM,
    alphaMode: D2D1_ALPHA_MODE_PREMULTIPLIED,
};
fn v(x: f32, y: f32) -> Vector2 {
    Vector2 { X: x, Y: y }
}
fn bounds(r: Rect) -> D2D_RECT_F {
    D2D_RECT_F {
        left: r.x,
        top: r.y,
        right: r.right(),
        bottom: r.bottom(),
    }
}
fn rounded(r: Rect, radius: f32) -> D2D1_ROUNDED_RECT {
    let radius = radius.min(r.w.min(r.h) / 2.);
    D2D1_ROUNDED_RECT {
        rect: bounds(r),
        radiusX: radius,
        radiusY: radius,
    }
}
struct Dib {
    dc: HDC,
    bitmap: HBITMAP,
    previous: HGDIOBJ,
    pixels: *mut u8,
}
impl Dib {
    fn new(w: i32, h: i32) -> Result<Self> {
        if w <= 0 || h <= 0 || w as i64 * h as i64 > 33_554_432 {
            return Err(Error::from_hresult(E_INVALIDARG));
        }
        unsafe {
            let dc = CreateCompatibleDC(null_mut());
            if dc.is_null() {
                return Err(Error::from_thread());
            }
            let info = BITMAPINFO {
                bmiHeader: BITMAPINFOHEADER {
                    biSize: size_of::<BITMAPINFOHEADER>() as u32,
                    biWidth: w,
                    biHeight: -h,
                    biPlanes: 1,
                    biBitCount: 32,
                    biCompression: BI_RGB,
                    ..Default::default()
                },
                ..Default::default()
            };
            let mut bits = null_mut();
            let bitmap = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &mut bits, null_mut(), 0);
            if bitmap.is_null() {
                let err = Error::from_thread();
                DeleteDC(dc);
                return Err(err);
            }
            let previous = SelectObject(dc, bitmap);
            if previous.is_null() {
                let err = Error::from_thread();
                DeleteObject(bitmap);
                DeleteDC(dc);
                return Err(err);
            }
            Ok(Self {
                dc,
                bitmap,
                previous,
                pixels: bits.cast(),
            })
        }
    }
}
impl Drop for Dib {
    fn drop(&mut self) {
        unsafe {
            SelectObject(self.dc, self.previous);
            DeleteObject(self.bitmap);
            DeleteDC(self.dc);
        }
    }
}
#[derive(Clone, Copy, Debug, Hash, PartialEq, Eq)]
pub enum Face {
    Regular,
    Bold,
    Symbol,
}
#[derive(Clone, Copy, Debug, Hash, PartialEq, Eq)]
pub enum Align {
    Left,
    Center,
    Right,
}
type FontKey = (Face, Align, i32);
struct Cached {
    pixels: Arc<[u8]>,
    bitmap: ID2D1Bitmap,
    used: u64,
}
pub struct Canvas {
    target: ID2D1DCRenderTarget,
    factory: ID2D1Factory,
    write: IDWriteFactory,
    brush: ID2D1SolidColorBrush,
    sheen: OnceCell<Option<ID2D1RadialGradientBrush>>,
    fonts: RefCell<HashMap<FontKey, IDWriteTextFormat>>,
    cache: RefCell<HashMap<(usize, u8), Cached>>,
    serial: u64,
    opacity: Cell<f32>,
    dib: Dib,
    pub width: i32,
    pub height: i32,
    pub scale: f32,
}
impl Canvas {
    pub fn new(width: i32, height: i32, scale: f32) -> Result<Self> {
        let dib = Dib::new(width, height)?;
        unsafe {
            let factory: ID2D1Factory = D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, None)?;
            let write = DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED)?;
            let target = factory.CreateDCRenderTarget(&D2D1_RENDER_TARGET_PROPERTIES {
                r#type: D2D1_RENDER_TARGET_TYPE_SOFTWARE,
                pixelFormat: FORMAT,
                dpiX: 96.,
                dpiY: 96.,
                ..Default::default()
            })?;
            target.BindDC(
                WinDC(dib.dc),
                &RECT {
                    left: 0,
                    top: 0,
                    right: width,
                    bottom: height,
                },
            )?;
            target.SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
            let brush = target.CreateSolidColorBrush(&color(WHITE, 1.), None)?;
            Ok(Self {
                target,
                factory,
                write,
                brush,
                sheen: OnceCell::new(),
                fonts: RefCell::default(),
                cache: RefCell::default(),
                serial: 0,
                opacity: Cell::new(1.),
                dib,
                width,
                height,
                scale,
            })
        }
    }
    pub fn transform(&self, x: f32, y: f32, k: f32) {
        unsafe {
            self.target.SetTransform(&Matrix3x2 {
                M11: k,
                M22: k,
                M31: x,
                M32: y,
                ..Default::default()
            })
        }
    }
    pub fn begin(&mut self, origin: Point) {
        self.serial += 1;
        self.opacity.set(1.);
        unsafe {
            self.target.BeginDraw();
            self.target.Clear(None);
        }
        self.transform(-origin.x * self.scale, -origin.y * self.scale, self.scale);
    }
    pub fn end(&mut self) -> Result<()> {
        unsafe {
            self.target.EndDraw(None, None)?;
        }
        if self.serial.is_multiple_of(12) || self.cache.borrow().len() > 96 {
            self.cache
                .get_mut()
                .retain(|_, entry| self.serial - entry.used < 3);
        }
        Ok(())
    }
    pub fn fade(&self, a: f32) {
        self.opacity.set(a.clamp(0., 1.))
    }
    pub fn push_clip(&self, r: Rect) {
        unsafe {
            self.target
                .PushAxisAlignedClip(&bounds(r), D2D1_ANTIALIAS_MODE_ALIASED)
        }
    }
    pub fn pop_clip(&self) {
        unsafe { self.target.PopAxisAlignedClip() }
    }
    fn ink(&self, c: Color) -> &ID2D1SolidColorBrush {
        unsafe { self.brush.SetColor(&color(c, self.opacity.get())) }
        &self.brush
    }
    pub fn fill(&self, r: Rect, radius: f32, c: Color) {
        if r.w <= 0. || r.h <= 0. {
            return;
        }
        unsafe {
            self.target
                .FillRoundedRectangle(&rounded(r, radius), self.ink(c))
        }
    }
    pub fn border(&self, r: Rect, radius: f32, width: f32, c: Color) {
        unsafe {
            self.target
                .DrawRoundedRectangle(&rounded(r, radius), self.ink(c), width, None)
        }
    }
    // Move one cached light over the rounded outline. The same brush spans
    // adjacent sides when the pointer reaches a corner.
    pub fn rim_light(&self, r: Rect, radius: f32, point: Point, span: f32) {
        unsafe {
            let Some(brush) = self.sheen.get_or_init(|| {
                let stops = [(0., 255), (0.18, 230), (0.48, 112), (0.76, 30), (1., 0)].map(
                    |(position, a)| D2D1_GRADIENT_STOP {
                        position,
                        color: color(alpha(WHITE, a), 1.),
                    },
                );
                let colors = self
                    .target
                    .CreateGradientStopCollection(&stops, D2D1_GAMMA_2_2, D2D1_EXTEND_MODE_CLAMP)
                    .ok()?;
                self.target
                    .CreateRadialGradientBrush(
                        &D2D1_RADIAL_GRADIENT_BRUSH_PROPERTIES {
                            center: v(point.x, point.y),
                            gradientOriginOffset: v(0., 0.),
                            radiusX: span,
                            radiusY: 64.,
                        },
                        None,
                        &colors,
                    )
                    .ok()
            }) else {
                return;
            };
            brush.SetCenter(v(point.x, point.y));
            brush.SetRadiusX(span);
            self.push_clip(rect(point.x - span, point.y - 64., span * 2., 128.));
            for (inset, width, strength) in [(2.55, 3.9, 0.15), (0.88, 1.06, 0.86)] {
                brush.SetOpacity(strength * self.opacity.get());
                self.target.DrawRoundedRectangle(
                    &rounded(r.inset(inset), radius - inset),
                    brush,
                    width,
                    None,
                );
            }
            self.pop_clip();
        }
    }
    pub fn line(&self, x: f32, y: f32, xx: f32, yy: f32, width: f32, c: Color) {
        unsafe {
            self.target
                .DrawLine(v(x, y), v(xx, yy), self.ink(c), width, None)
        }
    }
    pub fn dot(&self, x: f32, y: f32, r: f32, c: Color) {
        unsafe {
            self.target.FillEllipse(
                &D2D1_ELLIPSE {
                    point: v(x, y),
                    radiusX: r,
                    radiusY: r,
                },
                self.ink(c),
            )
        }
    }
    pub fn polygon(&self, points: &[(f32, f32)], c: Color) {
        let Some(&(x, y)) = points.first() else {
            return;
        };
        unsafe {
            let Ok(path) = self.factory.CreatePathGeometry() else {
                return;
            };
            let Ok(sink) = path.Open() else { return };
            sink.BeginFigure(v(x, y), D2D1_FIGURE_BEGIN_FILLED);
            for &(px, py) in &points[1..] {
                sink.AddLine(v(px, py))
            }
            sink.EndFigure(D2D1_FIGURE_END_CLOSED);
            if sink.Close().is_ok() {
                self.target.FillGeometry(&path, self.ink(c), None)
            }
        }
    }
    pub fn gradient(
        &self,
        r: Rect,
        radius: f32,
        from: (f32, f32),
        to: (f32, f32),
        stops: &[(f32, Color)],
    ) {
        unsafe {
            let colors = stops
                .iter()
                .map(|&(position, c)| D2D1_GRADIENT_STOP {
                    position,
                    color: color(c, self.opacity.get()),
                })
                .collect::<Vec<_>>();
            let Ok(brush) = self
                .target
                .CreateGradientStopCollection(&colors, D2D1_GAMMA_2_2, D2D1_EXTEND_MODE_CLAMP)
                .and_then(|s| {
                    self.target.CreateLinearGradientBrush(
                        &D2D1_LINEAR_GRADIENT_BRUSH_PROPERTIES {
                            startPoint: v(from.0, from.1),
                            endPoint: v(to.0, to.1),
                        },
                        None,
                        &s,
                    )
                })
            else {
                return;
            };
            self.target
                .FillRoundedRectangle(&rounded(r, radius), &brush);
        }
    }
    pub fn vertical(&self, r: Rect, radius: f32, a: Color, b: Color) {
        self.gradient(
            r,
            radius,
            (r.x, r.y),
            (r.x, r.bottom()),
            &[(0., a), (1., b)],
        )
    }
    pub fn image(&self, image: &Image, r: Rect, opacity: f32) {
        let mut cache = self.cache.borrow_mut();
        // DrawBitmap's linear filter samples four texels. Prefilter large icons
        // once, in premultiplied space, so curved edges stay smooth at Dock size.
        let mut levels = 0u8;
        let (mut w, mut h) = (image.width, image.height);
        let target = (r.w.max(r.h) * self.scale).max(1.);
        if w == h && w <= 512 {
            while w >= 24 && w % 2 == 0 && w as f32 >= target * 1.9 && levels < 4 {
                w /= 2;
                h /= 2;
                levels += 1;
            }
        }
        let key = (image.data.as_ptr() as usize, levels);
        unsafe {
            let entry = match cache.entry(key) {
                std::collections::hash_map::Entry::Occupied(entry) => entry.into_mut(),
                std::collections::hash_map::Entry::Vacant(entry) => {
                    let small = (levels > 0).then(|| image.box_filter(levels));
                    let pixels = small.as_ref().map_or(image.data.as_ref(), |v| v.as_slice());
                    let Ok(bitmap) = self.target.CreateBitmap(
                        D2D_SIZE_U {
                            width: w,
                            height: h,
                        },
                        Some(pixels.as_ptr().cast()),
                        w * 4,
                        &D2D1_BITMAP_PROPERTIES {
                            pixelFormat: FORMAT,
                            dpiX: 96.,
                            dpiY: 96.,
                        },
                    ) else {
                        return;
                    };
                    entry.insert(Cached {
                        pixels: image.data.clone(),
                        bitmap,
                        used: self.serial,
                    })
                }
            };
            debug_assert!(Arc::ptr_eq(&image.data, &entry.pixels));
            entry.used = self.serial;
            self.target.DrawBitmap(
                &entry.bitmap,
                Some(&bounds(r)),
                opacity * self.opacity.get(),
                D2D1_BITMAP_INTERPOLATION_MODE_LINEAR,
                None,
            );
        }
    }
    fn font(&self, face: Face, align: Align, size: f32) -> Result<IDWriteTextFormat> {
        let key = (face, align, (size * 10.).round() as i32);
        if let Some(font) = self.fonts.borrow().get(&key) {
            return Ok(font.clone());
        }
        let family = if face == Face::Symbol {
            w!("Segoe Fluent Icons")
        } else {
            w!("Microsoft YaHei UI")
        };
        let weight = if face == Face::Bold {
            DWRITE_FONT_WEIGHT_BOLD
        } else {
            DWRITE_FONT_WEIGHT_NORMAL
        };
        unsafe {
            let f = self.write.CreateTextFormat(
                family,
                None,
                weight,
                DWRITE_FONT_STYLE_NORMAL,
                DWRITE_FONT_STRETCH_NORMAL,
                size,
                w!("zh-CN"),
            )?;
            f.SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP)?;
            f.SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER)?;
            f.SetTextAlignment(match align {
                Align::Left => DWRITE_TEXT_ALIGNMENT_LEADING,
                Align::Center => DWRITE_TEXT_ALIGNMENT_CENTER,
                Align::Right => DWRITE_TEXT_ALIGNMENT_TRAILING,
            })?;
            if face != Face::Symbol {
                let ellipsis = self.write.CreateEllipsisTrimmingSign(&f)?;
                f.SetTrimming(
                    &DWRITE_TRIMMING {
                        granularity: DWRITE_TRIMMING_GRANULARITY_CHARACTER,
                        ..Default::default()
                    },
                    &ellipsis,
                )?;
            }
            let mut fonts = self.fonts.borrow_mut();
            if fonts.len() > 96 {
                fonts.clear()
            }
            fonts.insert(key, f.clone());
            Ok(f)
        }
    }
    pub fn text(&self, text: &str, r: Rect, size: f32, face: Face, align: Align, c: Color) {
        if r.w <= 0. || r.h <= 0. || text.is_empty() {
            return;
        }
        if let Ok(font) = self.font(face, align, size) {
            unsafe {
                self.target.DrawText(
                    &text.encode_utf16().collect::<Vec<_>>(),
                    &font,
                    &bounds(r),
                    self.ink(c),
                    D2D1_DRAW_TEXT_OPTIONS_CLIP,
                    DWRITE_MEASURING_MODE_NATURAL,
                )
            }
        }
    }
    pub fn label(&self, text: &str, r: Rect, size: f32, c: Color) {
        self.text(text, r, size, Face::Regular, Align::Left, c)
    }
    pub fn bold(&self, text: &str, r: Rect, size: f32, c: Color) {
        self.text(text, r, size, Face::Bold, Align::Left, c)
    }
    pub fn center(&self, text: &str, r: Rect, size: f32, c: Color) {
        self.text(text, r, size, Face::Regular, Align::Center, c)
    }
    pub fn symbol(&self, ch: char, x: f32, y: f32, size: f32, c: Color) {
        self.text(
            &ch.to_string(),
            rect(x - size, y - size, 2. * size, 2. * size),
            size,
            Face::Symbol,
            Align::Center,
            c,
        )
    }
    pub fn measure(&self, text: &str, size: f32, face: Face) -> f32 {
        unsafe {
            let Ok(layout) = self.font(face, Align::Left, size).and_then(|f| {
                self.write.CreateTextLayout(
                    &text.encode_utf16().collect::<Vec<_>>(),
                    &f,
                    4096.,
                    100.,
                )
            }) else {
                return 0.;
            };
            let mut metrics = DWRITE_TEXT_METRICS::default();
            let _ = layout.GetMetrics(&mut metrics);
            metrics.width
        }
    }
    pub fn pixels(&mut self) -> &mut [u8] {
        // EndDraw has flushed writes to the top-down 32-bit DIB. The mutable
        // borrow excludes further painting or presentation until it is released.
        unsafe {
            GdiFlush();
            std::slice::from_raw_parts_mut(self.dib.pixels, (self.width * self.height * 4) as usize)
        }
    }
    pub fn snapshot(&mut self) -> Image {
        Image::new(
            self.width as u32,
            self.height as u32,
            self.pixels().to_vec(),
        )
    }
    pub fn present(&self, window: HWND, x: i32, y: i32, opacity: f32) -> Result<()> {
        let blend = BLENDFUNCTION {
            BlendOp: AC_SRC_OVER as u8,
            BlendFlags: 0,
            SourceConstantAlpha: (255. * opacity).round() as u8,
            AlphaFormat: AC_SRC_ALPHA as u8,
        };
        unsafe {
            if UpdateLayeredWindow(
                window,
                null_mut(),
                &POINT { x, y },
                &SIZE {
                    cx: self.width,
                    cy: self.height,
                },
                self.dib.dc,
                &POINT::default(),
                0,
                &blend,
                ULW_ALPHA,
            ) == 0
            {
                return Err(Error::from_thread());
            }
        }
        Ok(())
    }
    pub fn blit(&self, dc: HDC) {
        unsafe {
            BitBlt(
                dc,
                0,
                0,
                self.width,
                self.height,
                self.dib.dc,
                0,
                0,
                SRCCOPY,
            );
        }
    }
    pub fn png(&mut self, path: &Path) -> io::Result<()> {
        let mut encoder = png::Encoder::new(
            io::BufWriter::new(std::fs::File::create(path)?),
            self.width as u32,
            self.height as u32,
        );
        encoder.set_color(png::ColorType::Rgba);
        encoder.set_depth(png::BitDepth::Eight);
        let mut rgba = self.pixels().to_vec();
        for pixel in rgba.as_chunks_mut::<4>().0 {
            pixel.swap(0, 2);
            let a = pixel[3] as u32;
            if a != 0 && a != 255 {
                for c in &mut pixel[..3] {
                    *c = ((*c as u32 * 255 + a / 2) / a).min(255) as u8
                }
            }
        }
        let mut writer = encoder.write_header()?;
        writer.write_image_data(&rgba)?;
        writer.finish()?;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn alpha_and_text_survive_gdi_bridge() {
        let _com = crate::os::Apartment::init(true).unwrap();
        let mut c = Canvas::new(160, 60, 1.).unwrap();
        c.begin(Point::default());
        c.fill(rect(12., 12., 30., 30.), 7., alpha(0xff0000, 128));
        c.bold("Cove 设置", rect(50., 4., 106., 52.), 15., INK);
        c.end().unwrap();
        let img = c.snapshot();
        assert_eq!(img.pixel(0, 0), [0; 4]);
        assert_eq!(img.pixel(25, 25), [0, 0, 128, 128]);
        assert!((50..150).any(|x| (8..48).any(|y| img.pixel(x, y)[3] > 180)));
    }
}
