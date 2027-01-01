//! Straight RGBA. Direct2D premultiplies brush colors when compositing into BGRA.
#[derive(Clone, Copy)]
pub struct GlassSpec {
    pub tint: [f32; 4],
    pub blur: f32,
    pub saturation: f32,
    pub frost: [f32; 4],
    pub spec: [f32; 4],
    pub fallback: [f32; 4],
}
pub const fn rgba(rgb: u32, a: f32) -> [f32; 4] {
    [
        ((rgb >> 16) & 255) as f32 / 255.,
        ((rgb >> 8) & 255) as f32 / 255.,
        (rgb & 255) as f32 / 255.,
        a,
    ]
}
pub const MICRO_LIGHT: GlassSpec = GlassSpec {
    tint: rgba(0xffffff, 0.70),
    blur: 24.,
    saturation: 1.25,
    frost: rgba(0x141a28, 0.075),
    spec: rgba(0xffffff, 0.85),
    fallback: rgba(0xf8f9fb, 1.),
};
pub const MICRO_DARK: GlassSpec = GlassSpec {
    tint: rgba(0x181b25, 0.66),
    blur: 24.,
    saturation: 1.25,
    frost: rgba(0xffffff, 0.085),
    spec: rgba(0xffffff, 0.10),
    fallback: rgba(0x161922, 1.),
};
use margin_protocols::interaction::TOOLBAR_DIP;
pub const TOOLBAR_W: f32 = TOOLBAR_DIP.0 as f32;
pub const TOOLBAR_H: f32 = TOOLBAR_DIP.1 as f32;
pub const TOOLBAR_R: f32 = 10.;
pub const TOOLBAR_PAD: f32 = 3.;
pub const TB_BTN_H: f32 = 26.;
pub const TB_BTN_R: f32 = 7.;
pub const PILL_H: f32 = 26.;
pub const PILL_R: f32 = 13.;
pub const PILL_PAD: (f32, f32) = (10., 11.);
pub const DOT: f32 = 6.;
pub const DOT_DONE: f32 = 12.;
pub const SHADOW_MARGIN: f32 = 24.;
pub const ACCENT_LIGHT: u32 = 0x9a6324;
pub const ACCENT_DARK: u32 = 0xddb16f;
pub const OK_LIGHT: u32 = 0x2e9460;
pub const OK_DARK: u32 = 0x7ccb97;
pub const WARN_LIGHT: u32 = 0xb7791f;
pub const WARN_DARK: u32 = 0xe3b25e;
pub fn spec(dark: bool) -> GlassSpec {
    if dark {
        MICRO_DARK
    } else {
        MICRO_LIGHT
    }
}
pub fn accent(dark: bool) -> u32 {
    if dark {
        ACCENT_DARK
    } else {
        ACCENT_LIGHT
    }
}
pub fn primary(dark: bool) -> u32 {
    if dark {
        0xeceef3
    } else {
        0x14171e
    }
}
