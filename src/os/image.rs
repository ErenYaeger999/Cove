//! PBGRA images are immutable. Share pixels across views, never share a COM bitmap across threads.
use super::{reg_string, string, wide};
use crate::apps::App;
use std::{
    mem::size_of,
    path::{Path, PathBuf},
    ptr::{null, null_mut},
    sync::Arc,
};
use windows::{
    Win32::{
        Foundation::{E_INVALIDARG, GENERIC_READ, SIZE},
        Graphics::{Gdi::HPALETTE, Imaging::*},
        System::Com::{CLSCTX_INPROC_SERVER, CoCreateInstance},
        UI::{
            Shell::{
                IShellItemImageFactory, SHCreateItemFromParsingName, SIIGBF_BIGGERSIZEOK,
                SIIGBF_ICONONLY,
            },
            WindowsAndMessaging::HICON as Icon,
        },
    },
    core::{Error, Interface, PCWSTR, Result},
};
use windows_sys::Win32::{
    Foundation::HWND,
    Graphics::Gdi::DeleteObject,
    System::Com::CoTaskMemFree,
    UI::{Shell::*, WindowsAndMessaging::*},
};

#[derive(Clone, Debug)]
pub struct Image {
    pub width: u32,
    pub height: u32,
    pub data: Arc<[u8]>,
}
impl Image {
    pub fn new(width: u32, height: u32, data: Vec<u8>) -> Self {
        assert_eq!(data.len() as u64, width as u64 * height as u64 * 4);
        Self {
            width,
            height,
            data: data.into(),
        }
    }
    pub fn pixel(&self, x: i32, y: i32) -> [u8; 4] {
        let x = x.clamp(0, self.width as i32 - 1) as u32;
        let y = y.clamp(0, self.height as i32 - 1) as u32;
        let i = ((y * self.width + x) * 4) as usize;
        self.data[i..i + 4].try_into().unwrap()
    }
    // Some Shell providers return straight BGRA even for an image requested as
    // PBGRA. A channel exceeding its coverage proves that sample is not premultiplied.
    // Normalize the whole straight-alpha image, including almost opaque edge pixels.
    fn normalize_icon(mut self) -> Self {
        let straight = self.data.as_chunks::<4>().0.iter().any(|p| {
            p[3] != 0 && p[3] != 255 && p[..3].iter().any(|&v| v > p[3].saturating_add(2))
        });
        for p in Arc::make_mut(&mut self.data).as_chunks_mut::<4>().0 {
            let a = p[3];
            if a == 255 {
                continue;
            }
            for v in &mut p[..3] {
                *v = if straight {
                    ((*v as u16 * a as u16 + 127) / 255) as u8
                } else {
                    (*v).min(a)
                }
            }
        }
        self
    }
    pub fn box_filter(&self, levels: u8) -> Vec<u8> {
        let n = 1usize << levels;
        let stride = self.width as usize * 4;
        let (w, h) = (self.width as usize / n, self.height as usize / n);
        let mut dest = vec![0; w * h * 4];
        for y in 0..h {
            for x in 0..w {
                let mut sum = [0usize; 4];
                for row in 0..n {
                    let start = (y * n + row) * stride + x * n * 4;
                    for pixel in self.data[start..start + n * 4].as_chunks::<4>().0 {
                        for i in 0..4 {
                            sum[i] += pixel[i] as usize
                        }
                    }
                }
                for i in 0..4 {
                    dest[(y * w + x) * 4 + i] = ((sum[i] + n * n / 2) / (n * n)) as u8
                }
            }
        }
        dest
    }
    pub fn trim(&self) -> Option<Self> {
        let (mut left, mut top, mut right, mut bottom) = (self.width, self.height, 0, 0);
        for (i, p) in self.data.as_chunks::<4>().0.iter().enumerate() {
            if p[3] < 10 {
                continue;
            }
            let (x, y) = (i as u32 % self.width, i as u32 / self.width);
            left = left.min(x);
            right = right.max(x + 1);
            top = top.min(y);
            bottom = bottom.max(y + 1);
        }
        if left >= right || top >= bottom {
            return None;
        }
        let size = (right - left).max(bottom - top);
        if size >= self.width.min(self.height) * 95 / 100 {
            return Some(self.clone());
        }
        let ox = (left + right) as i32 / 2 - size as i32 / 2;
        let oy = (top + bottom) as i32 / 2 - size as i32 / 2;
        let mut out = vec![0; (size * size * 4) as usize];
        for y in 0..size {
            for x in 0..size {
                let (sx, sy) = (ox + x as i32, oy + y as i32);
                if sx >= 0 && sy >= 0 && sx < self.width as i32 && sy < self.height as i32 {
                    let i = ((y * size + x) * 4) as usize;
                    out[i..i + 4].copy_from_slice(&self.pixel(sx, sy))
                }
            }
        }
        Some(Self::new(size, size, out))
    }
}

fn factory() -> Result<IWICImagingFactory> {
    unsafe { CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER) }
}
fn dims(source: &IWICBitmapSource) -> Result<(u32, u32)> {
    let (mut w, mut h) = (0, 0);
    unsafe { source.GetSize(&mut w, &mut h)? }
    if w == 0 || h == 0 || w > 65535 || h > 65535 || w as u64 * h as u64 > 200_000_000 {
        return Err(Error::from_hresult(E_INVALIDARG));
    }
    Ok((w, h))
}
fn decode(
    f: &IWICImagingFactory,
    source: &IWICBitmapSource,
    area: Option<WICRect>,
) -> Result<Image> {
    let (w, h) = if let Some(r) = area.as_ref() {
        (r.Width as u32, r.Height as u32)
    } else {
        dims(source)?
    };
    if w as u64 * h as u64 > 33_554_432 {
        return Err(Error::from_hresult(E_INVALIDARG));
    }
    unsafe {
        let converter = f.CreateFormatConverter()?;
        converter.Initialize(
            source,
            &GUID_WICPixelFormat32bppPBGRA,
            WICBitmapDitherTypeNone,
            None,
            0.,
            WICBitmapPaletteTypeCustom,
        )?;
        let mut buf = vec![0u8; (w * h * 4) as usize];
        converter.CopyPixels(area.as_ref().map_or(null(), |r| r), w * 4, &mut buf)?;
        Ok(Image::new(w, h, buf))
    }
}
fn orientation(frame: &IWICBitmapFrameDecode) -> u32 {
    use windows::Win32::System::Com::StructuredStorage::{PROPVARIANT, PropVariantToUInt32};
    unsafe {
        let Ok(meta) = frame.GetMetadataQueryReader() else {
            return 1;
        };
        for query in [
            windows::core::w!("/app1/ifd/{ushort=274}"),
            windows::core::w!("/ifd/{ushort=274}"),
        ] {
            let mut value = PROPVARIANT::default();
            if meta.GetMetadataByName(query, &mut value).is_ok()
                && let Ok(orientation @ 1..=8) = PropVariantToUInt32(&value)
            {
                return orientation;
            }
        }
    }
    1
}
// Apply EXIF to the final crop only. WIC has already multiplied RGB by alpha.
fn wallpaper_pixels(mut img: Image, orientation: u32) -> Image {
    for pixel in Arc::make_mut(&mut img.data).as_chunks_mut::<4>().0 {
        let a = 255 - pixel[3] as u16;
        if a != 0 {
            for (c, background) in pixel[..3].iter_mut().zip([92u16, 69, 48]) {
                *c = c.saturating_add(((background * a + 127) / 255) as u8)
            }
            pixel[3] = 255;
        }
    }
    if !(2..=8).contains(&orientation) {
        return img;
    }
    let (w, h) = (img.width, img.height);
    let (out_w, out_h) = if orientation >= 5 { (h, w) } else { (w, h) };
    let mut data = vec![0; img.data.len()];
    for (i, pixel) in img.data.as_chunks::<4>().0.iter().enumerate() {
        let (x, y) = (i as u32 % w, i as u32 / w);
        let (u, v) = match orientation {
            2 => (w - 1 - x, y),
            3 => (w - 1 - x, h - 1 - y),
            4 => (x, h - 1 - y),
            5 => (y, x),
            6 => (h - 1 - y, x),
            7 => (h - 1 - y, w - 1 - x),
            8 => (y, w - 1 - x),
            _ => unreachable!(),
        };
        let j = ((v * out_w + u) * 4) as usize;
        data[j..j + 4].copy_from_slice(pixel)
    }
    Image::new(out_w, out_h, data)
}
pub fn wallpaper(path: &Path, width: u32, height: u32) -> Result<Image> {
    if width == 0 || height == 0 || width as u64 * height as u64 > 33_554_432 {
        return Err(Error::from_hresult(E_INVALIDARG));
    }
    let f = factory()?;
    unsafe {
        let decoder = f.CreateDecoderFromFilename(
            PCWSTR(wide(path).as_ptr()),
            None,
            GENERIC_READ,
            WICDecodeMetadataCacheOnDemand,
        )?;
        if decoder.GetContainerFormat()? == GUID_ContainerFormatGif || decoder.GetFrameCount()? != 1
        {
            return Err(Error::from_hresult(E_INVALIDARG));
        }
        let frame = decoder.GetFrame(0)?;
        let exif = orientation(&frame);
        let (width, height) = if exif >= 5 {
            (height, width)
        } else {
            (width, height)
        };
        let (w, h) = dims(&frame)?;
        // Clip before scaling. A panoramic source should not allocate an enormous intermediate image.
        let (cw, ch) = if w as u64 * height as u64 > h as u64 * width as u64 {
            (((h as u64 * width as u64 / height as u64) as u32).max(1), h)
        } else {
            (w, ((w as u64 * height as u64 / width as u64) as u32).max(1))
        };
        let clip = f.CreateBitmapClipper()?;
        clip.Initialize(
            &frame,
            &WICRect {
                X: ((w - cw) / 2) as i32,
                Y: ((h - ch) / 2) as i32,
                Width: cw as i32,
                Height: ch as i32,
            },
        )?;
        let scaler = f.CreateBitmapScaler()?;
        scaler.Initialize(&clip, width, height, WICBitmapInterpolationModeFant)?;
        Ok(wallpaper_pixels(decode(&f, &scaler.cast()?, None)?, exif))
    }
}
pub fn system_path() -> Option<PathBuf> {
    let mut buf = vec![0; 32768];
    unsafe {
        SystemParametersInfoW(
            SPI_GETDESKWALLPAPER,
            buf.len() as u32,
            buf.as_mut_ptr().cast(),
            0,
        );
    }
    [
        Some(PathBuf::from(string(&buf))),
        reg_string(r"Control Panel\Desktop", "WallPaper").map(PathBuf::from),
        std::env::var_os("APPDATA")
            .map(|p| PathBuf::from(p).join(r"Microsoft\Windows\Themes\TranscodedWallpaper")),
    ]
    .into_iter()
    .flatten()
    .find(|p| p.is_file())
}
pub fn icon(handle: HICON) -> Option<Image> {
    if handle.is_null() {
        return None;
    }
    let f = factory().ok()?;
    let bitmap = unsafe { f.CreateBitmapFromHICON(Icon(handle)) }.ok()?;
    decode(&f, &bitmap.cast().ok()?, None)
        .ok()
        .map(Image::normalize_icon)
}
fn shell(path: &str) -> Option<Image> {
    unsafe {
        let f = factory().ok()?;
        let image: IShellItemImageFactory =
            SHCreateItemFromParsingName(PCWSTR(wide(path).as_ptr()), None).ok()?;
        let h = image
            .GetImage(
                SIZE { cx: 144, cy: 144 },
                SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK,
            )
            .ok()?;
        let bitmap =
            f.CreateBitmapFromHBITMAP(h, HPALETTE::default(), WICBitmapUsePremultipliedAlpha);
        DeleteObject(h.0);
        decode(&f, &bitmap.ok()?.cast().ok()?, None)
            .ok()?
            .normalize_icon()
            .trim()
    }
}
pub fn app_icon(app: &App) -> Option<Image> {
    let app_id = app.app_id();
    if !app_id.is_empty()
        && let Some(img) = shell(&format!(r"shell:AppsFolder\{app_id}"))
    {
        return Some(img);
    }
    for path in [
        app.exe(),
        app.pin
            .as_ref()
            .map(|p| p.launch.as_str())
            .unwrap_or_default(),
    ] {
        if !path.starts_with('\\')
            && Path::new(path).is_absolute()
            && Path::new(path).is_file()
            && let Some(img) = shell(path)
        {
            return Some(img);
        }
    }
    let win = app.windows.first()?;
    let hwnd = win.hwnd as HWND;
    if super::pid(hwnd) != win.pid {
        return None;
    }
    unsafe {
        for i in [ICON_BIG, ICON_SMALL2, ICON_SMALL] {
            let mut h = 0usize;
            if SendMessageTimeoutW(
                hwnd,
                WM_GETICON,
                i as usize,
                0,
                SMTO_ABORTIFHUNG | SMTO_BLOCK,
                75,
                &mut h,
            ) != 0
                && let Some(img) = icon(h as HICON).and_then(|img| img.trim())
            {
                return Some(img);
            }
        }
        icon(GetClassLongPtrW(hwnd, GCLP_HICON) as HICON)?.trim()
    }
}

pub fn recycle_full() -> Option<bool> {
    let mut info = SHQUERYRBINFO {
        cbSize: size_of::<SHQUERYRBINFO>() as u32,
        ..Default::default()
    };
    // All volumes, count only. Never enumerate deleted files or read their names.
    (unsafe { SHQueryRecycleBinW(null(), &mut info) } >= 0 && info.i64NumItems >= 0)
        .then_some(info.i64NumItems > 0)
}
pub fn recycle_icon(full: bool) -> Option<Image> {
    let id = if full {
        SIID_RECYCLERFULL
    } else {
        SIID_RECYCLER
    };
    unsafe {
        let mut info = SHSTOCKICONINFO {
            cbSize: size_of::<SHSTOCKICONINFO>() as u32,
            ..Default::default()
        };
        if SHGetStockIconInfo(id, SHGSI_ICONLOCATION, &mut info) >= 0 {
            let mut h = null_mut();
            let n = PrivateExtractIconsW(
                info.szPath.as_ptr(),
                info.iIcon,
                128,
                128,
                &mut h,
                null_mut(),
                1,
                0,
            );
            if n == 1 && !h.is_null() {
                let img = icon(h).and_then(|img| img.trim());
                DestroyIcon(h);
                if img.is_some() {
                    return img;
                }
            }
        }
        if SHGetStockIconInfo(id, SHGSI_ICON | SHGSI_LARGEICON, &mut info) < 0 {
            return None;
        }
        let img = icon(info.hIcon).and_then(|img| img.trim());
        DestroyIcon(info.hIcon);
        img
    }
}

pub struct BinNotifications(u32);
impl BinNotifications {
    pub fn subscribe(hwnd: HWND, msg: u32) -> Self {
        unsafe {
            let mut folder = null_mut();
            if SHGetSpecialFolderLocation(null_mut(), CSIDL_BITBUCKET as i32, &mut folder) < 0 {
                return Self(0);
            }
            let entry = SHChangeNotifyEntry {
                pidl: folder,
                fRecursive: 1,
            };
            let token = SHChangeNotifyRegister(
                hwnd,
                SHCNRF_ShellLevel | SHCNRF_InterruptLevel,
                SHCNE_ALLEVENTS as i32,
                msg,
                1,
                &entry,
            );
            CoTaskMemFree(folder.cast());
            Self(token)
        }
    }
}
impl Drop for BinNotifications {
    fn drop(&mut self) {
        if self.0 != 0 {
            unsafe {
                SHChangeNotifyDeregister(self.0);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn windows_supplies_both_bin_states() {
        let _com = super::super::Apartment::init(true).unwrap();
        let a = recycle_icon(false).unwrap();
        let b = recycle_icon(true).unwrap();
        assert!(a.width >= 24 && b.width >= 24);
        assert_ne!(a.data, b.data);
    }
    #[test]
    fn orients_every_exif_transform_and_preserves_opaque_crop() {
        let first = Image::new(3, 2, (1..=6).flat_map(|v| [v, 0, 0, 255]).collect());
        for (i, expected) in [
            [1, 2, 3, 4, 5, 6],
            [3, 2, 1, 6, 5, 4],
            [6, 5, 4, 3, 2, 1],
            [4, 5, 6, 1, 2, 3],
            [1, 4, 2, 5, 3, 6],
            [4, 1, 5, 2, 6, 3],
            [6, 3, 5, 2, 4, 1],
            [3, 6, 2, 5, 1, 4],
        ]
        .into_iter()
        .enumerate()
        {
            let output = wallpaper_pixels(first.clone(), i as u32 + 1);
            assert_eq!(
                (output.width, output.height),
                if i < 4 { (3, 2) } else { (2, 3) }
            );
            assert_eq!(
                output
                    .data
                    .as_chunks::<4>()
                    .0
                    .iter()
                    .map(|px| px[0])
                    .collect::<Vec<_>>(),
                expected
            );
        }
        let image = wallpaper_pixels(Image::new(2, 1, vec![0, 0, 0, 0, 0, 0, 128, 128]), 1);
        assert_eq!(image.pixel(0, 0), [92, 69, 48, 255]);
        assert_eq!(image.pixel(1, 0), [46, 34, 152, 255]);
    }
    #[test]
    fn crop_keeps_aspect() {
        let mut data = vec![0; 16 * 16 * 4];
        for y in 1..=8 {
            for x in 1..=4 {
                data[(y * 16 + x) * 4 + 3] = 255;
            }
        }
        let img = Image::new(16, 16, data).trim().unwrap();
        assert_eq!((img.width, img.height), (8, 8));
        assert_eq!(
            img.data
                .as_chunks::<4>()
                .0
                .iter()
                .filter(|p| p[3] > 0)
                .count(),
            32
        );
    }
}

#[cfg(test)]
mod audit {
    use super::*;
    use crate::{
        apps, config,
        motion::{Point, rect},
        os::{Apartment, shell},
        ui::canvas::Canvas,
    };
    #[test]
    fn downsizing_averages_edge_coverage() {
        let icon = Image::new(
            2,
            2,
            vec![128, 0, 0, 128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
        );
        assert_eq!(icon.box_filter(1), [32, 0, 0, 32]);
    }
    #[test]
    fn preserves_premultiplied_edges_and_internal_whites() {
        let pixels = vec![0, 0, 0, 0, 30, 52, 80, 95, 0, 0, 0, 192, 255, 255, 255, 255];
        assert_eq!(
            Image::new(4, 1, pixels.clone())
                .normalize_icon()
                .data
                .as_ref(),
            pixels
        );
        let straight = Image::new(
            4,
            1,
            vec![
                255, 255, 255, 0, 255, 96, 32, 64, 180, 40, 30, 220, 255, 255, 255, 255,
            ],
        );
        let valid = straight.normalize_icon();
        assert_eq!(valid.pixel(0, 0), [0; 4]);
        assert_eq!(valid.pixel(1, 0), [64, 24, 8, 64]);
        assert_eq!(valid.pixel(2, 0), [155, 35, 26, 220]);
        assert_eq!(valid.pixel(3, 0), [255; 4]);
        assert_eq!(valid.clone().normalize_icon().data, valid.data);
    }
    #[test]
    #[ignore = "opt-in local rendering of the installed Shell icons"]
    fn local_shell_edges() {
        let _com = Apartment::init(true).unwrap();
        let Some(path) = std::env::var_os("COVE_ICON_CHECK") else {
            return;
        };
        let raw = apps::group(shell::pins(&config::home()), shell::windows(), &[]);
        let icons: Vec<_> = raw.iter().filter_map(app_icon).take(14).collect();
        assert!(!icons.is_empty());
        let w = icons.len() as i32 * 110;
        let mut c = Canvas::new(w, 222, 1.).unwrap();
        c.begin(Point::default());
        c.fill(rect(0., 0., w as f32, 111.), 0., 0xff1b1c23);
        c.fill(rect(0., 111., w as f32, 111.), 0., 0xff646981);
        for (i, icon) in icons.iter().enumerate() {
            let mut count = 0;
            let mut invalid = 0;
            let mut empty = 0;
            for p in icon.data.as_chunks::<4>().0 {
                if p[3] == 255 {
                    continue;
                }
                if p[3] != 0 {
                    count += 1
                }
                if p[..3].iter().any(|v| *v > p[3]) {
                    if p[3] == 0 { empty += 1 } else { invalid += 1 }
                }
            }
            assert_eq!(
                (invalid, empty),
                (0, 0),
                "sample #{i} has invalid transparent pixels among {count} edges"
            );
            c.image(icon, rect(5. + i as f32 * 110., 5., 100., 100.), 1.);
            c.image(icon, rect(28. + i as f32 * 110., 138., 54., 54.), 1.);
        }
        c.end().unwrap();
        c.png(Path::new(&path)).unwrap()
    }
}
