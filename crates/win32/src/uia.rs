//! UI Automation providers can block indefinitely. Bound the caller and number of outstanding queries.
use margin_contract::PhysicalRect;
use std::io;
#[derive(Default, Debug, Clone)]
pub struct FocusedElement {
    /// A positive UIA assertion, not a hard denial when false. Use editable_hint for gating.
    pub is_editable: bool,
    pub is_enabled: bool,
    pub is_read_only: bool,
    pub is_non_text_control: bool,
    pub has_positive_editable: bool,
    pub is_password: bool,
    pub control_type: i32,
    pub class_name: String,
    pub caret_rect: Option<PhysicalRect>,
    pub selection_rect: Option<PhysicalRect>,
    /// ValuePattern describes the whole field, never treat that as an implicit selection.
    pub value: Option<String>,
    pub selected_text: Option<String>,
}
impl FocusedElement {
    pub fn editable_hint(&self) -> Option<bool> {
        if self.is_password || !self.is_enabled || self.is_read_only || self.is_non_text_control {
            Some(false)
        } else {
            self.has_positive_editable.then_some(true)
        }
    }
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
        rx.recv_timeout(Duration::from_millis(350))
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
    fn non_text_control(ty: UIA_CONTROLTYPE_ID) -> bool {
        [
            UIA_ButtonControlTypeId,
            UIA_CheckBoxControlTypeId,
            UIA_RadioButtonControlTypeId,
            UIA_ListItemControlTypeId,
            UIA_TreeItemControlTypeId,
            UIA_MenuItemControlTypeId,
            UIA_MenuControlTypeId,
            UIA_MenuBarControlTypeId,
            UIA_ScrollBarControlTypeId,
            UIA_SliderControlTypeId,
            UIA_TabItemControlTypeId,
            UIA_DataItemControlTypeId,
        ]
        .contains(&ty)
    }
    #[test]
    fn editable_hint_distinguishes_unsupported_patterns_from_explicit_denials() {
        for ty in [
            UIA_GroupControlTypeId,
            UIA_PaneControlTypeId,
            UIA_CustomControlTypeId,
        ] {
            let mut f = FocusedElement {
                is_enabled: true,
                is_non_text_control: non_text_control(ty),
                ..Default::default()
            };
            assert_eq!(f.editable_hint(), None);
            f.has_positive_editable = true;
            assert_eq!(f.editable_hint(), Some(true));
            for denied in [
                FocusedElement {
                    is_enabled: false,
                    ..f.clone()
                },
                FocusedElement {
                    is_password: true,
                    ..f.clone()
                },
                FocusedElement {
                    is_read_only: true,
                    ..f
                },
            ] {
                assert_eq!(denied.editable_hint(), Some(false));
            }
        }
        for ty in [
            UIA_ButtonControlTypeId,
            UIA_CheckBoxControlTypeId,
            UIA_RadioButtonControlTypeId,
            UIA_ListItemControlTypeId,
            UIA_TreeItemControlTypeId,
            UIA_MenuItemControlTypeId,
            UIA_MenuControlTypeId,
            UIA_MenuBarControlTypeId,
            UIA_ScrollBarControlTypeId,
            UIA_SliderControlTypeId,
            UIA_TabItemControlTypeId,
            UIA_DataItemControlTypeId,
        ] {
            let f = FocusedElement {
                is_enabled: true,
                has_positive_editable: true,
                is_non_text_control: non_text_control(ty),
                ..Default::default()
            };
            assert_eq!(f.editable_hint(), Some(false));
        }
    }
    unsafe fn query() -> windows::core::Result<FocusedElement> {
        let u: IUIAutomation = CoCreateInstance(&CUIAutomation, None, CLSCTX_INPROC_SERVER)?;
        let e = u.GetFocusedElement()?;
        let ty = e.CurrentControlType()?;
        let mut data = FocusedElement {
            is_password: e.CurrentIsPassword()?.as_bool(),
            is_enabled: e.CurrentIsEnabled()?.as_bool(),
            control_type: ty.0,
            is_non_text_control: non_text_control(ty),
            has_positive_editable: ty == UIA_EditControlTypeId,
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
        if let Some(read_only) = value.as_ref().and_then(|v| v.CurrentIsReadOnly().ok()) {
            data.is_read_only = read_only.as_bool();
            data.has_positive_editable |= !data.is_read_only;
        }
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
            if [UIA_EditControlTypeId, UIA_DocumentControlTypeId].contains(&ty) {
                if let Ok(doc) = p.DocumentRange() {
                    if let Some(read_only) = doc
                        .GetAttributeValue(UIA_IsReadOnlyAttributeId)
                        .ok()
                        .and_then(|flag| bool::try_from(&flag).ok())
                    {
                        data.is_read_only |= read_only;
                        data.has_positive_editable |= !read_only;
                    }
                    if value.is_none() && data.editable_hint() == Some(true) {
                        data.value = doc
                            .GetText(65537)
                            .ok()
                            .filter(|s| s.len() <= 65536)
                            .map(|s| s.to_string());
                    }
                }
            }
        }
        data.is_editable = data.editable_hint() == Some(true);
        if let Some(v) = value.filter(|_| data.is_editable) {
            data.value = v
                .CurrentValue()
                .ok()
                .filter(|s| s.len() <= 65536)
                .map(|s| s.to_string())
        }
        Ok(data)
    }
}
