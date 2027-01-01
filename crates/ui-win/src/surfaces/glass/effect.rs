//! Minimal WinRT effect graph. All indexed getters are fallible COM entry points.
use super::*;
use windows::{
    Foundation::{IPropertyValue, PropertyValue},
    Graphics::Effects::*,
    Win32::System::WinRT::Graphics::Direct2D::*,
};
use windows_core::{implement, GUID, HSTRING, PCWSTR};
#[implement(IGraphicsEffect, IGraphicsEffectSource, IGraphicsEffectD2D1Interop)]
struct Effect {
    id: GUID,
    name: HSTRING,
    props: Vec<IPropertyValue>,
    source: IGraphicsEffectSource,
}
impl IGraphicsEffectSource_Impl for Effect_Impl {}
impl IGraphicsEffect_Impl for Effect_Impl {
    fn Name(&self) -> Result<HSTRING> {
        Ok(self.name.clone())
    }
    fn SetName(&self, _: &HSTRING) -> Result<()> {
        Err(E_NOTIMPL.into())
    }
}
impl IGraphicsEffectD2D1Interop_Impl for Effect_Impl {
    fn GetEffectId(&self) -> Result<GUID> {
        Ok(self.id)
    }
    fn GetNamedPropertyMapping(
        &self,
        _: &PCWSTR,
        _: *mut u32,
        _: *mut GRAPHICS_EFFECT_PROPERTY_MAPPING,
    ) -> Result<()> {
        Err(E_INVALIDARG.into())
    }
    fn GetPropertyCount(&self) -> Result<u32> {
        Ok(self.props.len() as _)
    }
    fn GetProperty(&self, i: u32) -> Result<IPropertyValue> {
        self.props
            .get(i as usize)
            .cloned()
            .ok_or_else(|| E_INVALIDARG.into())
    }
    fn GetSource(&self, i: u32) -> Result<IGraphicsEffectSource> {
        if i == 0 {
            Ok(self.source.clone())
        } else {
            Err(E_INVALIDARG.into())
        }
    }
    fn GetSourceCount(&self) -> Result<u32> {
        Ok(1)
    }
}
pub(super) fn brush(comp: &Compositor, s: GlassSpec, scale: f32) -> Result<CompositionEffectBrush> {
    let key = HSTRING::from("Backdrop");
    let source = CompositionEffectSourceParameter::Create(&key)?.cast()?;
    let blur: IGraphicsEffect = Effect {
        id: CLSID_D2D1GaussianBlur,
        name: "Blur".into(),
        source,
        props: vec![
            PropertyValue::CreateSingle(s.blur * scale)?.cast()?,
            PropertyValue::CreateUInt32(1)?.cast()?,
            PropertyValue::CreateUInt32(1)?.cast()?,
        ],
    }
    .into();
    // D2D saturation uses the Rec.709 coefficients, preserving the luminance of the backdrop.
    let color: IGraphicsEffect = Effect {
        id: CLSID_D2D1Saturation,
        name: "Chroma".into(),
        source: blur.cast()?,
        props: vec![PropertyValue::CreateSingle(s.saturation)?.cast()?],
    }
    .into();
    let brush = comp.CreateEffectFactory(&color)?.CreateBrush()?;
    brush.SetSourceParameter(&key, &comp.CreateHostBackdropBrush()?)?;
    Ok(brush)
}
