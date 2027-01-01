use super::theme::*;
use margin_contract::{NativeOverlayEvent, TranslationAction};
pub const CENTERS: [f32; 4] = [16., 44., 72., 108.];
pub const ICON_SIZE: f32 = 15.;
pub fn hit_test(x: f32, y: f32) -> Option<usize> {
    if !(0.0..TOOLBAR_H).contains(&y) {
        return None;
    }
    CENTERS
        .iter()
        .position(|&c| (c - 14.0..c + 14.0).contains(&x))
}
pub fn action(i: usize) -> Option<NativeOverlayEvent> {
    let action = match i {
        0 => TranslationAction::Translate,
        1 => TranslationAction::Explain,
        2 => TranslationAction::Summarize,
        3 => return Some(NativeOverlayEvent::ToolbarOpenSettings),
        _ => return None,
    };
    Some(NativeOverlayEvent::ToolbarAction { action })
}
#[cfg(windows)]
pub(super) fn draw(
    c: &super::glass::Canvas,
    hover: Option<usize>,
    press: Option<usize>,
) -> windows::core::Result<()> {
    let d = c.dark;
    let base = if d { 0xffffff } else { 0x141a28 };
    c.fill([89.5, 9., 90.5, 23.], 0., rgba(base, 0.11))?;
    for (i, x) in CENTERS.into_iter().enumerate() {
        let active = hover == Some(i);
        let pressed = press == Some(i) && active;
        let color = if i == 0 {
            accent(d)
        } else if active {
            primary(d)
        } else if d {
            0xaeb4c1
        } else {
            0x4a5163
        };
        let fill = match (i == 0, pressed, active) {
            (true, _, true) => rgba(color, if d { 0.17 } else { 0.14 }),
            (true, _, _) => rgba(color, if d { 0.10 } else { 0.08 }),
            (_, true, _) => rgba(base, if d { 0.10 } else { 0.085 }),
            (_, _, true) => rgba(base, if d { 0.06 } else { 0.05 }),
            _ => [0.; 4],
        };
        c.fill([x - 13., 3., x + 13., 29.], TB_BTN_R, fill)?;
        let scale = if pressed { 0.96 } else { 1. };
        let p = |a: f32, b: f32| [x + (a - 7.5) * scale, 16. + (b - 7.5) * scale];
        let ink = rgba(color, 1.);
        let path = |points: &[[f32; 2]]| -> windows::core::Result<()> {
            for line in points.windows(2) {
                let [a, b] = line[0];
                let [u, v] = line[1];
                c.line(p(a, b), p(u, v), 1.7 * scale, ink)?
            }
            Ok(())
        };
        match i {
            0 => {
                path(&[[0., 3.], [9., 3.]])?;
                path(&[[4., 0.], [4., 3.]])?;
                path(&[[7., 3.], [6., 6.], [4., 9.], [0.5, 11.]])?;
                path(&[[2., 5.], [4., 8.], [7., 10.]])?;
                path(&[[7.5, 14.5], [11., 6.], [14.5, 14.5]])?;
                path(&[[9., 11.5], [13., 11.5]])?;
            }
            1 => {
                c.circle(p(7.5, 7.5), 6.5 * scale, 1.7 * scale, ink)?;
                c.circle(p(7.5, 4.5), 1., 0., ink)?;
                path(&[[7.5, 7.], [7.5, 11.5]])?;
            }
            2 => {
                for (y, end) in [(2.5, 14.), (7.5, 14.), (12.5, 10.)] {
                    path(&[[1., y], [end, y]])?
                }
            }
            _ => {
                c.circle(p(7.5, 7.5), 2.0 * scale, 1.5, ink)?;
                let cog = |n: i32| {
                    let a = (n as f32 - 0.5) * std::f32::consts::TAU / 32.;
                    let r = if n % 4 < 2 { 6.7 } else { 5.25 };
                    p(7.5 + r * a.cos(), 7.5 + r * a.sin())
                };
                for n in 0..32 {
                    c.line(cog(n), cog(n + 1), 1.45, ink)?
                }
            }
        }
    }
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn four_icons_and_no_label_space() {
        assert_eq!(
            (TOOLBAR_W, TOOLBAR_H, TOOLBAR_R, ICON_SIZE),
            (124., 32., 10., 15.)
        );
        for (i, x) in CENTERS.into_iter().enumerate() {
            assert!(x - 13. >= 3. && x + 13. <= 121.);
            for y in [0., 16., 31.99] {
                for dx in [-14., 0., 13.99] {
                    assert_eq!(hit_test(x + dx, y), Some(i));
                }
            }
            assert!(action(i).is_some());
        }
        assert_eq!(hit_test(90., 16.), None);
        assert_eq!(hit_test(16., 32.), None);
        assert_eq!(hit_test(124., 0.), None);
        assert_eq!(action(3), Some(NativeOverlayEvent::ToolbarOpenSettings));
    }
}
