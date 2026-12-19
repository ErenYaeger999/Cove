//! Windows Composition supplies a live backdrop without readback or screen capture.
//! One host per visible glass surface keeps the z-order and rounded clipping local.
use super::*;
use crate::config::Finish;
use windows::{
    System::{DispatcherQueue, DispatcherQueueController},
    UI::{
        Composition::{Desktop::DesktopWindowTarget, *},
        ViewManagement::UISettings,
    },
    Win32::{
        Foundation::HWND as WinHwnd,
        System::WinRT::{Composition::ICompositorDesktopInterop, *},
    },
    core::{Interface, Result},
};
use windows_numerics::Vector2;

pub struct Composition {
    compositor: Compositor,
    queue: Option<DispatcherQueueController>,
    settings: UISettings,
}
impl Composition {
    pub fn new() -> Result<Self> {
        let settings = UISettings::new()?;
        let queue = if DispatcherQueue::GetForCurrentThread().is_err() {
            Some(unsafe {
                CreateDispatcherQueueController(DispatcherQueueOptions {
                    dwSize: size_of::<DispatcherQueueOptions>() as u32,
                    threadType: DQTYPE_THREAD_CURRENT,
                    apartmentType: DQTAT_COM_STA,
                })?
            })
        } else {
            None
        };
        Ok(Self {
            compositor: Compositor::new()?,
            queue,
            settings,
        })
    }
    pub fn enabled(&self) -> bool {
        let mut hc = windows_sys::Win32::UI::Accessibility::HIGHCONTRASTW::default();
        hc.cbSize = size_of_val(&hc) as u32;
        unsafe {
            SystemParametersInfoW(SPI_GETHIGHCONTRAST, hc.cbSize, (&raw mut hc).cast(), 0);
            GetSystemMetrics(SM_REMOTESESSION) == 0
                && hc.dwFlags & 1 == 0
                && self.settings.AdvancedEffectsEnabled().unwrap_or(false)
        }
    }
}
impl Drop for Composition {
    fn drop(&mut self) {
        let _ = self.compositor.Close();
        if let Some(q) = self.queue.take() {
            let _ = q.ShutdownQueueAsync();
        }
    }
}
// A single live effect samples the desktop. Only the alpha ramp is rendered
// to a surface. Stretch its central pixel and retain the four circular corners.
fn lens_mask(c: &Compositor, radius: f32, depth: f32) -> Result<CompositionNineGridBrush> {
    let inset = radius.round().max(1.);
    let side = 2. * inset + 1.;
    let size = Vector2 { X: side, Y: side };
    let gradient = c.CreateRadialGradientBrush()?;
    gradient.SetEllipseCenter(Vector2 { X: 0.5, Y: 0.5 })?;
    gradient.SetEllipseRadius(Vector2 { X: 0.5, Y: 0.5 })?;
    let stops = gradient.ColorStops()?;
    for (offset, opacity) in lens_stops(side * 0.5, depth) {
        let color = windows::UI::Color {
            A: opacity,
            R: 255,
            G: 255,
            B: 255,
        };
        stops.Append(&c.CreateColorGradientStopWithOffsetAndColor(offset, color)?)?;
    }
    let disk = c.CreateSpriteVisual()?;
    disk.SetSize(size)?;
    disk.SetBrush(&gradient)?;
    let surface = c.CreateVisualSurface()?;
    surface.SetSourceSize(size)?;
    surface.SetSourceVisual(&disk)?;
    let mask = c.CreateNineGridBrush()?;
    mask.SetSource(&c.CreateSurfaceBrushWithSurface(&surface)?)?;
    mask.SetInsets(inset)?;
    Ok(mask)
}

fn lens_stops(radius: f32, depth: f32) -> [(f32, u8); 10] {
    let fraction = (depth / radius).min(0.95);
    std::array::from_fn(|i| {
        if i == 0 {
            return (0., 255);
        }
        let t = (i - 1) as f32 / 8.;
        let offset = 1. - (1. - t) * fraction;
        let smooth = t * t * (3. - 2. * t);
        (offset, (255. - 242. * smooth).round() as u8)
    })
}

fn liquid(
    c: &Compositor,
    base: &CompositionBrush,
    radius: f32,
    depth: f32,
) -> Result<CompositionBrush> {
    let brush = c.CreateMaskBrush()?;
    brush.SetSource(base)?;
    brush.SetMask(&lens_mask(c, radius, depth)?)?;
    brush.cast()
}

pub struct Backdrop {
    target: DesktopWindowTarget,
    root: SpriteVisual,
    base: CompositionBrush,
    shape: CompositionRoundedRectangleGeometry,
    window: Native,
    last: Option<(i32, i32, i32, Finish, bool)>,
    opacity: f32,
}
impl Backdrop {
    pub fn new(composition: &Composition) -> Result<Self> {
        let c = &composition.compositor;
        let window = Native::create(
            "STATIC",
            "Cove Backdrop",
            WS_POPUP,
            WS_EX_TOPMOST
                | WS_EX_NOACTIVATE
                | WS_EX_NOREDIRECTIONBITMAP
                | WS_EX_LAYERED
                | WS_EX_TOOLWINDOW
                | WS_EX_TRANSPARENT,
            Bounds::default(),
            null_mut(),
        )?;
        let one = 1i32;
        unsafe {
            if SetLayeredWindowAttributes(window.0, 0, 255, LWA_ALPHA) == 0 {
                return Err(windows::core::Error::from_thread());
            }
            windows::core::HRESULT(DwmSetWindowAttribute(
                window.0,
                DWMWA_USE_HOSTBACKDROPBRUSH as u32,
                (&raw const one).cast(),
                4,
            ))
            .ok()?;
        }
        let interop = c.cast::<ICompositorDesktopInterop>()?;
        let target = unsafe { interop.CreateDesktopWindowTarget(WinHwnd(window.0), false)? };
        let host = c.CreateHostBackdropBrush()?;
        let brush = super::tint::chroma(c, &host).or_else(|_| host.cast::<CompositionBrush>())?;
        let root = c.CreateSpriteVisual()?;
        let shape = c.CreateRoundedRectangleGeometry()?;
        root.SetClip(&c.CreateGeometricClipWithGeometry(&shape)?)?;
        target.SetRoot(&root)?;
        Ok(Self {
            target,
            root,
            shape,
            base: brush,
            window,
            last: None,
            opacity: 1.,
        })
    }
    pub fn hide(&self) {
        self.window.hide()
    }
    fn arrange(
        &mut self,
        b: Bounds,
        radius: f32,
        k: f32,
        finish: Finish,
        panel: bool,
    ) -> Result<()> {
        let key = (b.w(), b.h(), (radius * 100.).round() as i32, finish, panel);
        if self.last == Some(key) {
            return Ok(());
        }
        let size = Vector2 {
            X: b.w() as f32,
            Y: b.h() as f32,
        };
        self.root.SetSize(size)?;
        self.shape.SetSize(size)?;
        self.shape.SetCornerRadius(Vector2 {
            X: radius,
            Y: radius,
        })?;
        let depth = if panel { 13.5 } else { 9.5 } * k;
        // Older composition drivers can decline this brush combination.
        // Retain the rounded host blur in that case.
        let brush = if finish == Finish::Liquid && radius > 0. {
            liquid(&self.root.Compositor()?, &self.base, radius, depth).ok()
        } else {
            None
        };
        self.root.SetBrush(brush.as_ref().unwrap_or(&self.base))?;
        self.last = Some(key);
        Ok(())
    }
    pub fn present(
        &mut self,
        above: HWND,
        b: Bounds,
        k: f32,
        finish: Finish,
        panel: bool,
        opacity: f32,
    ) -> Result<()> {
        if finish == Finish::Solid || opacity <= 0. {
            self.hide();
            return Ok(());
        }
        let radius = crate::ui::glass::radius(
            if panel {
                crate::ui::glass::Kind::Panel
            } else {
                crate::ui::glass::Kind::Dock
            },
            b.h() as f32 / k,
        ) * k;
        self.arrange(b, radius, k, finish, panel)?;
        if self.opacity != opacity {
            self.root.SetOpacity(opacity)?;
            self.opacity = opacity
        }
        unsafe {
            if SetWindowPos(
                self.window.0,
                above,
                b.left,
                b.top,
                b.w(),
                b.h(),
                SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW,
            ) == 0
            {
                return Err(windows::core::Error::from_thread());
            }
        }
        Ok(())
    }
}
impl Drop for Backdrop {
    fn drop(&mut self) {
        self.hide();
        let _ = self.target.Close();
        let _ = self.root.Close();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn coverage_falls_smoothly_towards_the_rim() {
        for k in [1., 1.25, 1.5, 2., 3.] {
            for (r, d) in [(26., 9.5), (28., 13.5)] {
                let stops = lens_stops(r * k, d * k);
                assert_eq!(stops[0], (0., 255));
                assert_eq!(stops[9], (1., 13));
                assert!(
                    stops
                        .windows(2)
                        .all(|p| p[0].0 < p[1].0 && p[0].1 >= p[1].1)
                );
            }
        }
    }
    #[test]
    fn composition_attaches_to_a_hidden_host() {
        let _com = Apartment::init(true).unwrap();
        let comp = Composition::new().unwrap();
        if !comp.enabled() {
            return;
        }
        let host = comp.compositor.CreateHostBackdropBrush().unwrap();
        super::super::tint::chroma(&comp.compositor, &host).unwrap();
        let mut blur = Backdrop::new(&comp).unwrap();
        for (finish, panel) in [
            (Finish::Liquid, false),
            (Finish::Frost, false),
            (Finish::Liquid, true),
        ] {
            blur.arrange(Bounds::new(0, 0, 720, 140), 46., 1.5, finish, panel)
                .unwrap();
            let mask = blur.root.Brush().unwrap().cast::<CompositionMaskBrush>();
            assert_eq!(mask.is_ok(), finish == Finish::Liquid);
            if let Ok(brush) = mask {
                let grid = brush
                    .Mask()
                    .unwrap()
                    .cast::<CompositionNineGridBrush>()
                    .unwrap();
                assert_eq!(grid.LeftInset().unwrap(), 46.);
                assert_eq!(grid.TopInset().unwrap(), 46.);
                assert!(!grid.IsCenterHollow().unwrap());
            }
        }
        assert_eq!(unsafe { IsWindowVisible(blur.window.0) }, 0);
    }
}
