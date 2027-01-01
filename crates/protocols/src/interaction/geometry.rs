//! All inputs and outputs are physical pixels. Widths already include DPI scaling.
use margin_contract::{PhysicalPoint as Point, PhysicalRect as Rect};
pub const TOOLBAR_DIP: (u32, u32) = (124, 32);
pub fn top_clearance(scale: f64) -> i32 {
    ((6. * scale).round() as i32).max(6)
}
struct Limits {
    l: i32,
    t: i32,
    r: i32,
    b: i32,
}
impl Limits {
    fn new(a: Rect, w: i32, h: i32, g: i32, top: i32) -> Self {
        let l = a.left + g;
        let t = a.top + g + top;
        Self {
            l,
            t,
            r: (a.right() - w - g).max(l),
            b: (a.bottom() - h - g).max(t),
        }
    }
    fn at(&self, x: i32, y: i32) -> Point {
        Point {
            x: x.clamp(self.l, self.r),
            y: y.clamp(self.t, self.b),
        }
    }
}
pub fn compute_result_card_anchor(
    a: Rect,
    s: Rect,
    w: i32,
    h: i32,
    gap: i32,
    top_safe_margin: i32,
) -> Point {
    let g = gap.max(0);
    let m = Limits::new(a, w, h, g, top_safe_margin.max(0));
    if s.right() + g <= m.r {
        return m.at(s.right() + g, s.top);
    }
    if s.bottom() + g <= m.b {
        return m.at(s.left, s.bottom() + g);
    }
    if s.left - g - w >= m.l {
        return m.at(s.left - g - w, s.top);
    }
    if s.top - g - h >= m.t {
        return m.at(s.left, s.top - g - h);
    }
    let right = a.right() - s.right();
    let below = a.bottom() - s.bottom();
    let left = s.left - a.left;
    if right >= below.max(left) {
        m.at(m.r, s.top)
    } else if below >= left {
        m.at(s.left, m.b)
    } else {
        m.at(m.l, s.top)
    }
}
pub fn compute_toolbar_anchor(a: Rect, s: Rect, w: i32, h: i32, scale: f64) -> Point {
    let gap = ((8. * scale).round() as i32).max(4);
    let m = Limits::new(a, w, h, gap, top_clearance(scale));
    m.at(
        s.right() - w,
        if s.bottom() + gap <= m.b {
            s.bottom() + gap
        } else {
            s.top - h - gap
        },
    )
}
pub fn compute_input_pill_anchor(a: Rect, caret: Rect, w: i32, h: i32, scale: f64) -> Point {
    let gap = ((8. * scale).round() as i32).max(4);
    let m = Limits::new(a, w, h, gap, top_clearance(scale));
    m.at(
        caret.left,
        if caret.bottom() + gap <= m.b {
            caret.bottom() + gap
        } else {
            caret.top - h - gap
        },
    )
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn sides() {
        let a = Rect {
            left: 0,
            top: 0,
            width: 500,
            height: 400,
        };
        let rect = |left, top, width| Rect {
            left,
            top,
            width,
            height: 30,
        };
        let pos = |r| compute_result_card_anchor(a, r, 100, 100, 10, 6);
        assert_eq!(pos(rect(20, 0, 20)), Point { x: 50, y: 16 });
        assert_eq!(pos(rect(420, 20, 20)), Point { x: 390, y: 60 });
        assert_eq!(pos(rect(420, 300, 20)), Point { x: 310, y: 290 });
        assert_eq!(pos(rect(50, 300, 400)), Point { x: 50, y: 190 });
        let p = compute_toolbar_anchor(a, rect(5, 0, 10), 124, 32, 1.);
        assert_eq!(p, Point { x: 8, y: 38 });
        assert!(compute_input_pill_anchor(a, rect(50, 350, 2), 90, 30, 1.).y < 350);
    }
}
