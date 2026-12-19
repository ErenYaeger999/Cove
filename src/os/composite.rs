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
use windows_numerics::{Vector2, Vector3};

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
struct Band {
    sprite: SpriteVisual,
    shape: CompositionRoundedRectangleGeometry,
}
impl Band {
    fn new(c: &Compositor, root: &ContainerVisual, brush: &CompositionBrush) -> Result<Self> {
        let shape = c.CreateRoundedRectangleGeometry()?;
        let sprite = c.CreateSpriteVisual()?;
        sprite.SetBrush(brush)?;
        sprite.SetClip(&c.CreateGeometricClipWithGeometry(&shape)?)?;
        root.Children()?.InsertAtTop(&sprite)?;
        Ok(Self { sprite, shape })
    }
    fn update(&self, w: f32, h: f32, r: f32, inset: f32, alpha: f32) -> Result<()> {
        self.sprite.SetOpacity(alpha)?;
        if alpha == 0. {
            return Ok(());
        }
        let size = Vector2 {
            X: w - inset * 2.,
            Y: h - inset * 2.,
        };
        self.shape.SetSize(size)?;
        self.shape.SetCornerRadius(Vector2 {
            X: r - inset,
            Y: r - inset,
        })?;
        self.sprite.SetSize(size)?;
        self.sprite.SetOffset(Vector3 {
            X: inset,
            Y: inset,
            Z: 0.,
        })
    }
}
pub struct Backdrop {
    target: DesktopWindowTarget,
    root: ContainerVisual,
    bands: Vec<Band>,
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
        let root = c.CreateContainerVisual()?;
        root.SetClip(&c.CreateInsetClip()?)?;
        target.SetRoot(&root)?;
        let bands = (0..5)
            .map(|_| Band::new(c, &root, &brush))
            .collect::<Result<_>>()?;
        Ok(Self {
            target,
            root,
            bands,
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
        let w = b.w() as f32;
        let h = b.h() as f32;
        self.root.SetSize(Vector2 { X: w, Y: h })?;
        // Gradually transition from the sharp rim to the frosted body. Each band
        // contributes only the remaining alpha needed for the desired coverage.
        let coverage = if finish == Finish::Liquid {
            [0.16, 0.33, 0.58, 0.82, 1.]
        } else {
            [1.; 5]
        };
        let mut used = 0.;
        for (i, band) in self.bands.iter().enumerate() {
            let inset = [0., 1.7, 3.3, 5.4, 8.0][i] * k * if panel { 1.32 } else { 1. };
            let alpha = if used >= 1. {
                0.
            } else {
                (coverage[i] - used) / (1. - used)
            };
            band.update(w, h, radius, inset, alpha)?;
            used = coverage[i];
        }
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
        }
        assert_eq!(unsafe { IsWindowVisible(blur.window.0) }, 0);
    }
}
