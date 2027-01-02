use super::{glass::Canvas, theme::*};
use margin_contract::InputPillMode as Mode;
use windows::{
    core::{w, Interface, Result, PCWSTR},
    Win32::Graphics::{
        Direct2D::{Common::D2D_POINT_2F, *},
        DirectWrite::*,
    },
};
pub(super) struct Pill {
    pub width: f32,
    mode: Mode,
    parts: Vec<(IDWriteTextLayout, f32, bool)>,
    params: IDWriteRenderingParams3,
}
fn layout(
    factory: &IDWriteFactory3,
    fallback: &IDWriteFontFallback,
    s: &str,
    mono: bool,
) -> Result<(IDWriteTextLayout, f32)> {
    unsafe {
        let family = if mono {
            w!("Cascadia Mono")
        } else {
            w!("Inter")
        };
        let fmt: IDWriteTextFormat1 = factory
            .CreateTextFormat(
                family,
                None,
                DWRITE_FONT_WEIGHT_MEDIUM,
                DWRITE_FONT_STYLE_NORMAL,
                DWRITE_FONT_STRETCH_NORMAL,
                if mono { 10.5 } else { 12. },
                w!("zh-CN"),
            )?
            .cast()?;
        fmt.SetFontFallback(fallback)?;
        fmt.SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP)?;
        fmt.SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER)?;
        if !mono {
            if let Ok(fmt) = fmt.cast::<IDWriteTextFormat3>() {
                let _ = fmt.SetFontAxisValues(&[DWRITE_FONT_AXIS_VALUE {
                    axisTag: DWRITE_FONT_AXIS_TAG_OPTICAL_SIZE,
                    value: 10.5,
                }]);
            }
        }
        let text: Vec<u16> = s.encode_utf16().collect();
        let layout = factory.CreateTextLayout(&text, &fmt, 330., PILL_H)?;
        let mut metrics = Default::default();
        layout.GetMetrics(&mut metrics)?;
        Ok((layout, metrics.widthIncludingTrailingWhitespace))
    }
}
impl Pill {
    pub fn new(mode: Mode, text: &str, hint: Option<&str>) -> Result<Self> {
        let (main, extra) = match mode {
            Mode::Translating => ("译写中…", "Esc"),
            Mode::Done => ("已译写", "Ctrl+Z 撤回"),
            Mode::Failover => ("已切备用通道", "译写中…"),
            Mode::Error => ("译写失败", ""),
        };
        let text = if text.is_empty() { main } else { text };
        let (text, hint) = text
            .split_once('·')
            .map(|(s, h)| (s.trim(), h.trim()))
            .unwrap_or((text, hint.unwrap_or(extra)));
        unsafe {
            let factory: IDWriteFactory3 = DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED)?;
            let builder = factory.CreateFontFallbackBuilder()?;
            let ranges = [(0x2e80, 0x9fff), (0xf900, 0xfaff), (0xff00, 0xffef)]
                .map(|(first, last)| DWRITE_UNICODE_RANGE { first, last });
            builder.AddMapping(
                &ranges,
                &[
                    w!("MiSans").0,
                    w!("HarmonyOS Sans SC").0,
                    w!("Noto Sans SC").0,
                    w!("Microsoft YaHei UI").0,
                ],
                None,
                PCWSTR::null(),
                PCWSTR::null(),
                1.,
            )?;
            builder.AddMapping(
                &[DWRITE_UNICODE_RANGE {
                    first: 0,
                    last: 0x10ffff,
                }],
                &[w!("Consolas").0],
                None,
                PCWSTR::null(),
                w!("Cascadia Mono"),
                1.,
            )?;
            builder.AddMapping(
                &[DWRITE_UNICODE_RANGE {
                    first: 0,
                    last: 0x10ffff,
                }],
                &[
                    w!("Segoe UI Variable").0,
                    w!("Segoe UI").0,
                    w!("MiSans").0,
                    w!("Noto Sans SC").0,
                    w!("Microsoft YaHei UI").0,
                ],
                None,
                PCWSTR::null(),
                PCWSTR::null(),
                1.,
            )?;
            let fallback = builder.CreateFontFallback()?;
            let mut parts = vec![];
            let mut x = PILL_PAD.0 + if mode == Mode::Done { DOT_DONE } else { DOT } + 7.;
            let mut add = |s: &str, mono: bool, muted: bool| -> Result<()> {
                let (run, width) = layout(&factory, &fallback, s, mono)?;
                parts.push((run, x, muted));
                x += width;
                Ok(())
            };
            add(text, false, false)?;
            if !hint.is_empty() {
                add(" · ", false, true)?;
                if let Some(rest) = hint.strip_prefix("Ctrl+Z") {
                    add("Ctrl+Z", true, true)?;
                    if !rest.is_empty() {
                        add(rest, false, true)?
                    }
                } else {
                    add(hint, hint == "Esc", mode != Mode::Failover)?
                }
            }
            let params = factory.CreateCustomRenderingParams(
                2.2,
                1.,
                1.,
                0.,
                DWRITE_PIXEL_GEOMETRY_FLAT,
                DWRITE_RENDERING_MODE1_NATURAL_SYMMETRIC,
                DWRITE_GRID_FIT_MODE_DEFAULT,
            )?;
            Ok(Self {
                mode,
                width: (x + PILL_PAD.1).ceil().clamp(72., 360.),
                parts,
                params,
            })
        }
    }
    pub fn draw(&self, c: &Canvas, seconds: f32) -> Result<()> {
        let d = c.dark;
        if self.mode == Mode::Done {
            let ok = if d { OK_DARK } else { OK_LIGHT };
            c.circle([16., 13.], 6., 0., rgba(ok, if d { 0.14 } else { 0.11 }))?;
            c.line([12.8, 13.], [15.1, 15.4], 1.1, rgba(ok, 1.))?;
            c.line([15.1, 15.4], [19.4, 10.5], 1.1, rgba(ok, 1.))?;
        } else {
            let (color, period) = match self.mode {
                Mode::Failover => (if d { WARN_DARK } else { WARN_LIGHT }, 2.4),
                Mode::Error => (if d { 0xec8a80 } else { 0xd4483e }, 0.),
                _ => (accent(d), 1.6),
            };
            let wave = if period == 0. {
                1.
            } else {
                0.5 + 0.5 * (seconds * std::f32::consts::TAU / period).cos()
            };
            let r = 3. * (0.8 + wave * 0.2);
            c.circle(
                [13., 13.],
                r + 3.,
                0.,
                rgba(color, if d { 0.12 } else { 0.09 }),
            )?;
            c.circle([13., 13.], r, 0., rgba(color, 0.5 + 0.5 * wave))?;
        }
        unsafe {
            c.dc.SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
            c.dc.SetTextRenderingParams(&self.params);
            for (layout, x, muted) in &self.parts {
                let ink = if *muted {
                    if d {
                        0x7c8393
                    } else {
                        0x737a8b
                    }
                } else {
                    primary(d)
                };
                c.dc.DrawTextLayout(
                    D2D_POINT_2F { x: *x, y: 0. },
                    layout,
                    &c.brush(rgba(ink, 1.))?,
                    D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT,
                );
            }
        }
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn directwrite_metrics() {
        for m in [Mode::Translating, Mode::Done, Mode::Failover] {
            let pill = Pill::new(m, "", None).unwrap();
            assert!((72.0..360.0).contains(&pill.width))
        }
    }
}
