//! Windows Composition's native D2D saturation effect. The source is a host
//! backdrop, so the application never receives pixels belonging to other apps.
use std::sync::Mutex;
use windows::{
    Foundation::{IPropertyValue, PropertyValue},
    Graphics::Effects::*,
    UI::Composition::{
        CompositionBackdropBrush, CompositionBrush, CompositionEffectFactoryLoadStatus,
        CompositionEffectSourceParameter, Compositor,
    },
    Win32::{
        Foundation::{E_FAIL, E_INVALIDARG},
        Graphics::Direct2D::CLSID_D2D1Saturation,
        System::WinRT::Graphics::Direct2D::*,
    },
    core::{Error, GUID, HSTRING, Interface, PCWSTR, Result, implement},
};
#[implement(IGraphicsEffect, IGraphicsEffectSource, IGraphicsEffectD2D1Interop)]
struct Saturation {
    source: IGraphicsEffectSource,
    name: Mutex<HSTRING>,
    amount: f32,
}
impl IGraphicsEffectSource_Impl for Saturation_Impl {}
impl IGraphicsEffect_Impl for Saturation_Impl {
    fn Name(&self) -> Result<HSTRING> {
        Ok(self
            .name
            .lock()
            .map_err(|_| Error::from_hresult(E_FAIL))?
            .clone())
    }
    fn SetName(&self, name: &HSTRING) -> Result<()> {
        *self.name.lock().map_err(|_| Error::from_hresult(E_FAIL))? = name.clone();
        Ok(())
    }
}
impl IGraphicsEffectD2D1Interop_Impl for Saturation_Impl {
    fn GetEffectId(&self) -> Result<GUID> {
        Ok(CLSID_D2D1Saturation)
    }
    fn GetNamedPropertyMapping(
        &self,
        name: &PCWSTR,
        index: *mut u32,
        mapping: *mut GRAPHICS_EFFECT_PROPERTY_MAPPING,
    ) -> Result<()> {
        if name.is_null()
            || index.is_null()
            || mapping.is_null()
            || !unsafe { name.to_string() }.is_ok_and(|s| s.eq_ignore_ascii_case("Saturation"))
        {
            return Err(Error::from_hresult(E_INVALIDARG));
        }
        unsafe {
            *index = 0;
            *mapping = GRAPHICS_EFFECT_PROPERTY_MAPPING_DIRECT;
        }
        Ok(())
    }
    fn GetPropertyCount(&self) -> Result<u32> {
        Ok(1)
    }
    fn GetProperty(&self, index: u32) -> Result<IPropertyValue> {
        if index != 0 {
            return Err(Error::from_hresult(E_INVALIDARG));
        }
        PropertyValue::CreateSingle(self.amount)?.cast()
    }
    fn GetSourceCount(&self) -> Result<u32> {
        Ok(1)
    }
    fn GetSource(&self, index: u32) -> Result<IGraphicsEffectSource> {
        if index != 0 {
            return Err(Error::from_hresult(E_INVALIDARG));
        }
        Ok(self.source.clone())
    }
}
pub fn chroma(c: &Compositor, backdrop: &CompositionBackdropBrush) -> Result<CompositionBrush> {
    let name = HSTRING::from("Backdrop");
    let param = CompositionEffectSourceParameter::Create(&name)?;
    let fx: IGraphicsEffect = Saturation {
        source: param.cast()?,
        amount: 1.20,
        name: Mutex::new(HSTRING::from("Tint")),
    }
    .into();
    let factory = c.CreateEffectFactory(&fx)?;
    if !matches!(
        factory.LoadStatus()?,
        CompositionEffectFactoryLoadStatus::Success | CompositionEffectFactoryLoadStatus::Pending
    ) {
        factory.ExtendedError()?.ok()?;
        return Err(Error::from_hresult(E_FAIL));
    }
    let brush = factory.CreateBrush()?;
    brush.SetSourceParameter(&name, backdrop)?;
    brush.cast()
}
