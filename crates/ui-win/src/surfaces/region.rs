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
pub(super) struct Region {
    image: Dib,
    veil: Dib,
    origin: Point,
    start: Option<Point>,
    cursor: Point,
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
            let veil = Dib::new(1, 1)?;
            veil.bits.cast::<u32>().write(0x161411);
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
            Some(Self {
                origin,
                image,
                veil,
                start: None,
                cursor: Point {
                    x: p.x - origin.x,
                    y: p.y - origin.y,
                },
            })
        }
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
    /// Extract the small crop first, then release both GDI objects before PNG compression.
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
    pub fn paint(&self, hwnd: HWND) {
        unsafe {
            use windows_sys::Win32::UI::Controls::{
                BeginBufferedPaint, EndBufferedPaint, BPBF_COMPATIBLEBITMAP,
            };
            let target = GetDC(hwnd);
            if target.is_null() {
                return;
            }
            let (w, h) = (self.image.w, self.image.h);
            // Present the veil and cutout atomically, avoiding a bright flash on every move.
            let mut dc = null_mut();
            let frame = BeginBufferedPaint(
                target,
                &RECT {
                    left: 0,
                    top: 0,
                    right: w,
                    bottom: h,
                },
                BPBF_COMPATIBLEBITMAP,
                null(),
                &mut dc,
            );
            if frame == 0 {
                dc = target
            }
            let r = self.rect();
            BitBlt(dc, 0, 0, w, h, self.image.dc, 0, 0, SRCCOPY);
            let saved = SaveDC(dc);
            if r.width > 0 && r.height > 0 {
                ExcludeClipRect(dc, r.left, r.top, r.right(), r.bottom());
            }
            AlphaBlend(
                dc,
                0,
                0,
                w,
                h,
                self.veil.dc,
                0,
                0,
                1,
                1,
                BLENDFUNCTION {
                    BlendOp: 0,
                    BlendFlags: 0,
                    SourceConstantAlpha: 110,
                    AlphaFormat: 0,
                },
            );
            let amber = CreateSolidBrush(0x006fb1dd);
            let (x, y) = (self.cursor.x, self.cursor.y);
            FillRect(
                dc,
                &RECT {
                    left: 0,
                    top: y,
                    right: w,
                    bottom: y + 1,
                },
                amber,
            );
            FillRect(
                dc,
                &RECT {
                    left: x,
                    top: 0,
                    right: x + 1,
                    bottom: h,
                },
                amber,
            );
            RestoreDC(dc, saved);
            if self.start.is_some() {
                FrameRect(
                    dc,
                    &RECT {
                        left: r.left - 1,
                        top: r.top - 1,
                        right: r.right() + 1,
                        bottom: r.bottom() + 1,
                    },
                    amber,
                );
                let text: Vec<u16> = format!("{} × {}", r.width, r.height)
                    .encode_utf16()
                    .collect();
                let font = CreateFontW(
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
                    windows_sys::w!("Segoe UI"),
                );
                let old = SelectObject(dc, font);
                SetTextColor(dc, 0x00faffff);
                SetBkColor(dc, 0x00221916);
                let left = (x + 14).min(w - 138).max(0);
                let top = (y + 16).min(h - 32).max(0);
                let bounds = RECT {
                    left,
                    top,
                    right: left + 130,
                    bottom: top + 26,
                };
                ExtTextOutW(
                    dc,
                    left + 9,
                    top + 3,
                    ETO_OPAQUE,
                    &bounds,
                    text.as_ptr(),
                    text.len() as _,
                    null(),
                );
                SelectObject(dc, old);
                DeleteObject(font);
            }
            DeleteObject(amber);
            if frame != 0 {
                EndBufferedPaint(frame, 1);
            }
            ReleaseDC(hwnd, target);
        }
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
        let mut region = Region {
            image,
            veil: Dib::new(1, 1).unwrap(),
            origin: Point { x: -8, y: -4 },
            start: None,
            cursor: Point::default(),
        };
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
