//! UI Automation providers can block indefinitely. Bound the caller and number of outstanding queries.
use margin_contract::PhysicalRect;
use std::io;
#[derive(Default, Debug, Clone)]
pub struct FocusedElement {
    pub is_editable: bool,
    pub is_password: bool,
    pub control_type: i32,
    pub class_name: String,
    pub caret_rect: Option<PhysicalRect>,
    pub selection_rect: Option<PhysicalRect>,
    /// ValuePattern describes the whole field, never treat that as an implicit selection.
    pub value: Option<String>,
    pub selected_text: Option<String>,
}
#[cfg(not(windows))]
pub fn focused_element() -> io::Result<FocusedElement> {
    crate::unsupported()
}
#[cfg(windows)]
pub use platform::focused_element;
#[cfg(windows)]
mod platform {
    use super::*;
    use std::{
        sync::{
            mpsc::{sync_channel, SyncSender},
            OnceLock,
        },
        time::Duration,
    };
    use windows::Win32::{
        System::{Com::*, Ole::*, Variant::VT_R8},
        UI::Accessibility::*,
    };
    type Reply = SyncSender<io::Result<FocusedElement>>;
    pub fn focused_element() -> io::Result<FocusedElement> {
        static WORKER: OnceLock<SyncSender<Reply>> = OnceLock::new();
        let work = WORKER.get_or_init(|| {
            let (tx, rx) = sync_channel::<Reply>(1);
            std::thread::Builder::new()
                .name("margin-uia".into())
                .spawn(move || {
                    let Ok(_mta) = crate::Apartment::enter(COINIT_MULTITHREADED) else {
                        return;
                    };
                    while let Ok(result) = rx.recv() {
                        let _ = result.send(unsafe { query() }.map_err(io::Error::other));
                    }
                })
                .expect("UIA worker");
            tx
        });
        let (tx, rx) = sync_channel(1);
        work.try_send(tx).map_err(|_| io::ErrorKind::WouldBlock)?;
        rx.recv_timeout(Duration::from_millis(250))
            .map_err(|_| io::ErrorKind::TimedOut)?
    }
    fn union(current: Option<PhysicalRect>, mut r: PhysicalRect) -> PhysicalRect {
        if let Some(p) = current {
            let right = p.right().max(r.right());
            let bottom = p.bottom().max(r.bottom());
            r.left = p.left.min(r.left);
            r.top = p.top.min(r.top);
            r.width = right - r.left;
            r.height = bottom - r.top;
        }
        r
    }
    unsafe fn bounds(range: &IUIAutomationTextRange) -> Option<PhysicalRect> {
        let a = range.GetBoundingRectangles().ok()?;
        if a.is_null() {
            return None;
        }
        let result = (|| {
            if SafeArrayGetDim(a) != 1 || SafeArrayGetVartype(a).ok()? != VT_R8 {
                return None;
            }
            let start = SafeArrayGetLBound(a, 1).ok()?;
            let end = SafeArrayGetUBound(a, 1).ok()?;
            let mut out: Option<PhysicalRect> = None;
            for i in (start..=end.checked_sub(3)?).step_by(4).take(4096) {
                let mut v = [0f64; 4];
                for (n, x) in v.iter_mut().enumerate() {
                    SafeArrayGetElement(a, &(i + n as i32), (x as *mut f64).cast()).ok()?;
                }
                let [x, y, w, h] = v;
                if h <= 0. || w < 0. || v.iter().any(|q| !q.is_finite() || q.abs() > 10_000_000.) {
                    continue;
                }
                let r = PhysicalRect {
                    left: x.floor() as _,
                    top: y.floor() as _,
                    width: w.ceil() as _,
                    height: h.ceil() as _,
                };
                out = Some(union(out, r));
            }
            out
        })();
        let _ = SafeArrayDestroy(a);
        result
    }
    #[test]
    fn multiline_selection_bounds() {
        let first = PhysicalRect {
            left: -5,
            top: 12,
            width: 40,
            height: 16,
        };
        let next = PhysicalRect {
            left: -17,
            top: 28,
            width: 24,
            height: 16,
        };
        assert_eq!(
            union(Some(first), next),
            PhysicalRect {
                left: -17,
                top: 12,
                width: 52,
                height: 32
            }
        );
    }
    unsafe fn query() -> windows::core::Result<FocusedElement> {
        let u: IUIAutomation = CoCreateInstance(&CUIAutomation, None, CLSCTX_INPROC_SERVER)?;
        let e = u.GetFocusedElement()?;
        let mut data = FocusedElement {
            is_password: e.CurrentIsPassword()?.as_bool(),
            control_type: e.CurrentControlType()?.0,
            class_name: e.CurrentClassName().unwrap_or_default().to_string(),
            caret_rect: crate::foreground::caret_rect(),
            ..Default::default()
        };
        if data.is_password {
            return Ok(data);
        }
        let value = e
            .GetCurrentPatternAs::<IUIAutomationValuePattern>(UIA_ValuePatternId)
            .ok();
        data.is_editable = value
            .as_ref()
            .map_or(data.control_type == UIA_EditControlTypeId.0, |v| {
                v.CurrentIsReadOnly().is_ok_and(|b| !b.as_bool())
            });
        if let Ok(p) = e.GetCurrentPatternAs::<IUIAutomationTextPattern2>(UIA_TextPattern2Id) {
            let mut active = Default::default();
            if let Ok(c) = p.GetCaretRange(&mut active) {
                if active.as_bool() {
                    data.caret_rect = bounds(&c).or(data.caret_rect)
                }
            }
        }
        if let Ok(p) = e.GetCurrentPatternAs::<IUIAutomationTextPattern>(UIA_TextPatternId) {
            if let Ok(ranges) = p.GetSelection() {
                let mut selection = String::new();
                let mut remaining = 65536;
                for i in 0..ranges.Length().unwrap_or(0).min(256) {
                    if remaining <= 0 {
                        break;
                    }
                    let Ok(range) = ranges.GetElement(i) else {
                        continue;
                    };
                    let Ok(text) = range.GetText(remaining) else {
                        continue;
                    };
                    if text.is_empty() {
                        continue;
                    }
                    if !selection.is_empty() {
                        selection.push('\n');
                    }
                    remaining -= text.len() as i32 + 1;
                    selection.push_str(&text.to_string());
                    if let Some(r) = bounds(&range) {
                        data.selection_rect = Some(union(data.selection_rect, r));
                    }
                }
                if !selection.trim().is_empty() {
                    data.selected_text = Some(selection.trim().to_owned())
                }
            }
            if value.is_none()
                && [UIA_EditControlTypeId.0, UIA_DocumentControlTypeId.0]
                    .contains(&data.control_type)
            {
                if let Ok(doc) = p.DocumentRange() {
                    if let Ok(flag) = doc.GetAttributeValue(UIA_IsReadOnlyAttributeId) {
                        if let Ok(readonly) = bool::try_from(&flag) {
                            data.is_editable = !readonly
                        }
                    }
                    if data.is_editable {
                        data.value = doc
                            .GetText(65537)
                            .ok()
                            .filter(|s| s.len() <= 65536)
                            .map(|s| s.to_string());
                    }
                }
            }
        }
        if let Some(v) = value {
            data.value = v
                .CurrentValue()
                .ok()
                .filter(|s| s.len() <= 65536)
                .map(|s| s.to_string())
        }
        Ok(data)
    }
}
