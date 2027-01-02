//! A single immutable physical-pixel snapshot, independent of the composition device.
use margin_contract::{NativeOverlayEvent, PhysicalPoint as Point, PhysicalRect as Rect};
use std::ptr::{null, null_mut};
use windows_sys::Win32::{Foundation::*, Graphics::Gdi::*, UI::WindowsAndMessaging::*};

pub(super) struct Dib {
    pub dc: HDC,
    bitmap: HBITMAP,
    old: HGDIOBJ,
    bits: *mut u8,
    w: i32,
    h: i32,
}
impl Dib {
    pub fn new(w: i32, h: i32) -> Option<Self> {
        if w <= 0 || h <= 0 || i64::from(w) * i64::from(h) > i32::MAX as i64 / 4 {
            return None;
        }
        unsafe {
            let mut info: BITMAPINFO = std::mem::zeroed();
            info.bmiHeader.biSize = size_of::<BITMAPINFOHEADER>() as _;
            info.bmiHeader.biWidth = w;
            info.bmiHeader.biHeight = -h;
            info.bmiHeader.biPlanes = 1;
            info.bmiHeader.biBitCount = 32;
            let dc = CreateCompatibleDC(null_mut());
            if dc.is_null() {
                return None;
            }
            let mut bits = null_mut();
            let bitmap = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &mut bits, null_mut(), 0);
            if bitmap.is_null() {
                DeleteDC(dc);
                return None;
            }
            let old = SelectObject(dc, bitmap);
            if old.is_null() {
                DeleteObject(bitmap);
                DeleteDC(dc);
                return None;
            }
            Some(Self {
                dc,
                bitmap,
                old,
                bits: bits.cast(),
                w,
                h,
            })
        }
    }
    fn copy_to(&self, dc: HDC, r: Rect) {
        unsafe {
            BitBlt(
                dc, r.left, r.top, r.width, r.height, self.dc, r.left, r.top, SRCCOPY,
            );
        }
    }
    fn dimmed(&self) -> Option<Self> {
        let dimmed = Self::new(self.w, self.h)?;
        let len = (self.w * self.h) as usize;
        // The capture was flushed before accessing the top-down BGRX pixels.
        let src = unsafe { std::slice::from_raw_parts(self.bits.cast::<[u8; 4]>(), len) };
        let dst = unsafe { std::slice::from_raw_parts_mut(dimmed.bits.cast::<[u8; 4]>(), len) };
        let mix = |c: u8, veil: u16| ((u16::from(c) * 145 + veil * 110 + 127) / 255) as u8;
        for (&[b, g, r, _], pixel) in src.iter().zip(dst) {
            *pixel = [mix(b, 0x16), mix(g, 0x14), mix(r, 0x11), 0];
        }
        Some(dimmed)
    }
    fn crop(&self, r: Rect) -> Option<Vec<u8>> {
        if r.left < 0
            || r.top < 0
            || r.width < 6
            || r.height < 6
            || r.right() > self.w
            || r.bottom() > self.h
        {
            return None;
        }
        let mut rgb = Vec::with_capacity((r.width * r.height * 3) as _);
        for y in r.top..r.bottom() {
            let start = (y * self.w + r.left) * 4;
            let row = unsafe {
                std::slice::from_raw_parts(self.bits.add(start as _), (r.width * 4) as usize)
            };
            for &[b, g, r, _] in row.as_chunks::<4>().0 {
                rgb.extend([r, g, b]);
            }
        }
        Some(rgb)
    }
}
impl Drop for Dib {
    fn drop(&mut self) {
        unsafe {
            SelectObject(self.dc, self.old);
            DeleteObject(self.bitmap);
            DeleteDC(self.dc);
        }
    }
}
fn rect(left: i32, top: i32, width: i32, height: i32) -> Rect {
    Rect {
        left,
        top,
        width,
        height,
    }
}

fn intersection(a: Rect, b: Rect) -> Option<Rect> {
    let x = a.left.max(b.left);
    let y = a.top.max(b.top);
    let w = a.right().min(b.right()) - x;
    let h = a.bottom().min(b.bottom()) - y;
    (w > 0 && h > 0).then(|| rect(x, y, w, h))
}

/// Half-open A minus B: full-width top/bottom and the two remaining side strips.
fn rect_diff(a: Rect, b: Rect) -> impl Iterator<Item = Rect> {
    let parts = if let Some(i) = intersection(a, b) {
        [
            rect(a.left, a.top, a.width, i.top - a.top),
            rect(a.left, i.bottom(), a.width, a.bottom() - i.bottom()),
            rect(a.left, i.top, i.left - a.left, i.height),
            rect(i.right(), i.top, a.right() - i.right(), i.height),
        ]
    } else {
        [a, Rect::default(), Rect::default(), Rect::default()]
    };
    parts.into_iter().filter(|r| r.width > 0 && r.height > 0)
}

/// All coordinates are client pixels. The cursor may sit on the exclusive right/bottom edge.
fn lines(screen: Rect, cursor: Point, r: Rect) -> impl Iterator<Item = Rect> {
    let cross = [
        rect(0, cursor.y, screen.width, 1),
        rect(cursor.x, 0, 1, screen.height),
    ];
    let frame = rect(r.left - 1, r.top - 1, r.width + 2, r.height + 2);
    cross
        .into_iter()
        .chain(rect_diff(frame, r).filter(move |_| r.width > 0 && r.height > 0))
        .filter_map(move |line| intersection(line, screen))
}

fn bounds(r: Rect) -> RECT {
    RECT {
        left: r.left,
        top: r.top,
        right: r.right(),
        bottom: r.bottom(),
    }
}

fn badge_font(dc: HDC) -> Option<HFONT> {
    unsafe {
        let create = |face| {
            CreateFontW(
                -16,
                0,
                0,
                0,
                500,
                0,
                0,
                0,
                DEFAULT_CHARSET as _,
                0,
                0,
                ANTIALIASED_QUALITY as _,
                0,
                face,
            )
        };
        // GDI silently substitutes another face when Inter isn't installed.
        let font = create(windows_sys::w!("Inter"));
        if !font.is_null() {
            let old = SelectObject(dc, font);
            let mut face = [0u16; 32];
            GetTextFaceW(dc, face.len() as _, face.as_mut_ptr());
            SelectObject(dc, old);
            if String::from_utf16_lossy(&face).trim_end_matches('\0') == "Inter" {
                return Some(font);
            }
            DeleteObject(font);
        }
        let font = create(windows_sys::w!("Segoe UI"));
        (!font.is_null()).then_some(font)
    }
}

pub(super) struct Region {
    image: Dib,
    dimmed: Dib,
    back: Dib,
    amber: HBRUSH,
    font: HFONT,
    origin: Point,
    start: Option<Point>,
    cursor: Point,
    painted: bool,
    prev_cursor: Point,
    prev_rect: Rect,
    prev_badge: Option<Rect>,
    dirty: Vec<Rect>,
}
impl Drop for Region {
    fn drop(&mut self) {
        unsafe {
            DeleteObject(self.font);
            DeleteObject(self.amber);
        }
    }
}
impl Region {
    pub fn freeze() -> Option<Self> {
        unsafe {
            let origin = Point {
                x: GetSystemMetrics(SM_XVIRTUALSCREEN),
                y: GetSystemMetrics(SM_YVIRTUALSCREEN),
            };
            let w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            let h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            let image = Dib::new(w, h)?;
            let screen = GetDC(null_mut());
            if screen.is_null() {
                return None;
            }
            let ok = BitBlt(
                image.dc,
                0,
                0,
                w,
                h,
                screen,
                origin.x,
                origin.y,
                SRCCOPY | CAPTUREBLT,
            );
            GdiFlush();
            ReleaseDC(null_mut(), screen);
            if ok == 0 {
                return None;
            }
            let mut p = std::mem::zeroed();
            GetCursorPos(&mut p);
            Self::from_image(
                image,
                origin,
                Point {
                    x: p.x - origin.x,
                    y: p.y - origin.y,
                },
            )
        }
    }
    fn from_image(image: Dib, origin: Point, cursor: Point) -> Option<Self> {
        let dimmed = image.dimmed()?;
        let back = Dib::new(image.w, image.h)?;
        dimmed.copy_to(back.dc, rect(0, 0, image.w, image.h));
        let font = badge_font(back.dc)?;
        let amber = unsafe { CreateSolidBrush(0x006fb1dd) };
        if amber.is_null() {
            unsafe {
                DeleteObject(font);
            }
            return None;
        }
        unsafe {
            SetTextColor(back.dc, 0x00faffff);
            SetBkColor(back.dc, 0x00221916);
        }
        let mut region = Self {
            origin,
            image,
            dimmed,
            back,
            amber,
            font,
            start: None,
            cursor: Point::default(),
            painted: false,
            prev_cursor: Point::default(),
            prev_rect: Rect::default(),
            prev_badge: None,
            // Old/new crosshairs, borders and badges, plus two four-strip differences.
            dirty: Vec::with_capacity(22),
        };
        region.update(cursor, false);
        Some(region)
    }
    pub fn bounds(&self) -> Rect {
        Rect {
            left: self.origin.x,
            top: self.origin.y,
            width: self.image.w,
            height: self.image.h,
        }
    }
    pub fn update(&mut self, p: Point, down: bool) {
        self.cursor = Point {
            x: p.x.clamp(0, self.image.w),
            y: p.y.clamp(0, self.image.h),
        };
        if down {
            self.start = Some(self.cursor)
        }
    }
    fn rect(&self) -> Rect {
        let p = self.cursor;
        let q = self.start.unwrap_or(p);
        Rect {
            left: p.x.min(q.x),
            top: p.y.min(q.y),
            width: (p.x - q.x).abs(),
            height: (p.y - q.y).abs(),
        }
    }
    /// Extract the small crop first, then release GDI resources before PNG compression.
    pub fn finish(self) -> Option<NativeOverlayEvent> {
        let mut rect = self.rect();
        let rgb = self.image.crop(rect)?;
        rect.left += self.origin.x;
        rect.top += self.origin.y;
        drop(self);
        let (pixel_width, pixel_height) = (rect.width as u32, rect.height as u32);
        let png_bytes = super::encode_region_rgb(pixel_width, pixel_height, &rgb).ok()?;
        Some(NativeOverlayEvent::RegionCaptured {
            rect,
            pixel_width,
            pixel_height,
            png_bytes,
        })
    }
    pub fn paint(&mut self, hwnd: HWND, full: bool) {
        unsafe {
            let target = GetDC(hwnd);
            if !target.is_null() {
                self.render(target, full);
                ReleaseDC(hwnd, target);
            }
        }
    }

    fn render(&mut self, target: HDC, full: bool) {
        let (w, h) = (self.image.w, self.image.h);
        let screen = rect(0, 0, w, h);
        let r = self.rect();
        let badge = self.start.map(|_| {
            let left = (self.cursor.x + 14).min(w - 138).max(0);
            let top = (self.cursor.y + 16).min(h - 32).max(0);
            rect(left, top, 130.min(w), 26.min(h))
        });
        let dc = self.back.dc;
        let full = full || !self.painted;
        self.dirty.clear();
        if full {
            self.dimmed.copy_to(dc, screen);
            if r.width > 0 && r.height > 0 {
                self.image.copy_to(dc, r);
            }
        } else {
            // Reconstruct just the pixels obscured by the previous decorations. In
            // particular, a clamped badge can overlap the *unchanged* bright interior.
            for old in lines(screen, self.prev_cursor, self.prev_rect).chain(self.prev_badge) {
                self.dimmed.copy_to(dc, old);
                if let Some(inside) = intersection(old, r) {
                    self.image.copy_to(dc, inside);
                }
                self.dirty.push(old);
            }
            for lost in rect_diff(self.prev_rect, r) {
                self.dimmed.copy_to(dc, lost);
                self.dirty.push(lost);
            }
            for gained in rect_diff(r, self.prev_rect) {
                self.image.copy_to(dc, gained);
                self.dirty.push(gained);
            }
        }
        for line in lines(screen, self.cursor, r) {
            for part in rect_diff(line, r) {
                unsafe {
                    FillRect(dc, &bounds(part), self.amber);
                }
            }
            self.dirty.push(line);
        }
        if let Some(b) = badge {
            let text: Vec<u16> = format!("{} × {}", r.width, r.height)
                .encode_utf16()
                .collect();
            unsafe {
                let old = SelectObject(dc, self.font);
                ExtTextOutW(
                    dc,
                    b.left + 9,
                    b.top + 3,
                    ETO_OPAQUE | ETO_CLIPPED,
                    &bounds(b),
                    text.as_ptr(),
                    text.len() as _,
                    null(),
                );
                SelectObject(dc, old);
            }
            self.dirty.push(b);
        }
        // Never present a partially restored frame, even where dirty strips overlap.
        if full {
            self.back.copy_to(target, screen);
        } else {
            for &part in &self.dirty {
                self.back.copy_to(target, part);
            }
        }
        self.painted = true;
        self.prev_cursor = self.cursor;
        self.prev_rect = r;
        self.prev_badge = badge;
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn physical_crop_reversed_across_origin() {
        let image = Dib::new(10, 10).unwrap();
        unsafe {
            for i in 0..100 {
                image.bits.cast::<u32>().add(i).write(0x00123400 + i as u32)
            }
        }
        let mut region =
            Region::from_image(image, Point { x: -8, y: -4 }, Point::default()).unwrap();
        region.update(Point { x: 9, y: 10 }, true);
        region.update(Point { x: 3, y: 1 }, false);
        let NativeOverlayEvent::RegionCaptured {
            rect, png_bytes, ..
        } = region.finish().unwrap()
        else {
            panic!()
        };
        assert_eq!(
            rect,
            Rect {
                left: -5,
                top: -3,
                width: 6,
                height: 9
            }
        );
        let mut reader = png::Decoder::new(&png_bytes[..]).read_info().unwrap();
        let mut rgb = vec![0; reader.output_buffer_size()];
        reader.next_frame(&mut rgb).unwrap();
        assert_eq!(&rgb[..3], &[0x12, 0x34, 13]);
        assert_eq!(rgb.last(), Some(&98));
    }
    #[test]
    fn veil_is_baked_in_bgr_order_and_full_crop_stays_pristine() {
        let image = Dib::new(8, 8).unwrap();
        let pixels = unsafe { std::slice::from_raw_parts_mut(image.bits.cast::<[u8; 4]>(), 64) };
        pixels.fill([255, 0, 0, 0]);
        pixels[0] = [0, 0, 0, 0];
        pixels[63] = [255, 255, 255, 0];
        let screen = rect(0, 0, 8, 8);
        let original = image.crop(screen).unwrap();
        let dimmed = image.dimmed().unwrap().crop(screen).unwrap();
        assert_eq!(&dimmed[..6], &[7, 9, 9, 7, 9, 154]);
        assert_eq!(&dimmed[189..], &[152, 154, 154]);
        assert_eq!(image.crop(screen).unwrap(), original);
    }

    #[test]
    fn rectangle_difference_covers_each_changed_pixel_exactly_once() {
        let a = rect(2, 2, 6, 6);
        for b in [
            rect(3, 3, 4, 4),
            rect(2, 2, 7, 7),
            rect(0, 0, 2, 2),
            rect(9, 1, 1, 1),
            rect(4, 1, 5, 6),
            rect(5, 3, 0, 3),
            a,
        ] {
            for (from, to) in [(a, b), (b, a)] {
                let parts: Vec<_> = rect_diff(from, to).collect();
                assert!(parts.len() <= 4);
                assert!(parts.iter().all(|&p| intersection(p, from) == Some(p)));
                for y in 0..10 {
                    for x in 0..10 {
                        let has = |r: Rect| {
                            (r.left..r.right()).contains(&x) && (r.top..r.bottom()).contains(&y)
                        };
                        assert_eq!(
                            parts.iter().filter(|&&p| has(p)).count(),
                            usize::from(has(from) && !has(to))
                        );
                    }
                }
            }
        }
    }

    #[test]
    fn incremental_present_matches_full_after_shrink_reversal_and_clamping() {
        let image = Dib::new(320, 160).unwrap();
        unsafe {
            std::ptr::write_bytes(image.bits, 0xdd, 320 * 160 * 4);
        }
        let mut region =
            Region::from_image(image, Point { x: -180, y: -70 }, Point::default()).unwrap();
        let incremental = Dib::new(320, 160).unwrap();
        let full = Dib::new(320, 160).unwrap();
        let screen = rect(0, 0, 320, 160);
        let original = region.image.crop(screen).unwrap();
        region.render(incremental.dc, false);
        region.update(Point { x: 118, y: 58 }, true);
        for (x, y) in [
            (118, 58),
            (300, 150),
            (330, 170),
            (280, 130),
            (130, 80),
            (118, 90),
            (117, 92),
            (210, 23),
            (20, 40),
            (-10, -10),
            (319, 159),
            (118, 58),
        ] {
            region.update(Point { x, y }, false);
            region.render(incremental.dc, false);
            region.render(full.dc, true);
            unsafe {
                GdiFlush();
            }
            assert!(
                incremental.crop(screen) == full.crop(screen),
                "at ({x}, {y})"
            );
        }
        assert_eq!(region.image.crop(screen).unwrap(), original);
    }
    #[test]
    fn small_crop_is_rejected() {
        let image = Dib::new(8, 8).unwrap();
        assert!(image
            .crop(Rect {
                width: 5,
                height: 8,
                ..Default::default()
            })
            .is_none());
    }
}
