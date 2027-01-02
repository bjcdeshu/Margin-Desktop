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
/// Commit must still check both ValuePattern and TextPattern read-only evidence,
/// but needs no content, selection ranges or caret geometry.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum UiaQueryMask {
    Full,
    Selection,
    Draft,
    Commit,
}
#[cfg(any(windows, test))]
impl UiaQueryMask {
    fn selection(self) -> bool {
        matches!(self, Self::Full | Self::Selection)
    }
    fn value_and_caret(self) -> bool {
        matches!(self, Self::Full | Self::Draft)
    }
}
#[test]
fn query_mask_limits_content_to_its_consumer() {
    use UiaQueryMask::*;
    for (mask, selection, value) in [
        (Full, true, true),
        (Selection, true, false),
        (Draft, false, true),
        (Commit, false, false),
    ] {
        assert_eq!(
            (mask.selection(), mask.value_and_caret()),
            (selection, value)
        );
    }
}
pub fn focused_element() -> io::Result<FocusedElement> {
    focused_element_with(UiaQueryMask::Full)
}
#[cfg(not(windows))]
pub fn focused_element_with(_: UiaQueryMask) -> io::Result<FocusedElement> {
    crate::unsupported()
}
#[cfg(windows)]
pub use platform::focused_element_with;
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
    // Optional patterns commonly fail with unsupported/empty results. Those are
    // not reasons to churn the worker's COM instance; lost RPC connections are.
    #[derive(Default)]
    struct ComStatus {
        disconnected: bool,
    }
    impl ComStatus {
        fn observe(&mut self, err: &windows::core::Error) {
            use windows::Win32::Foundation::CO_E_OBJNOTCONNECTED;
            let code = err.code();
            // FACILITY_RPC or HRESULT_FROM_WIN32(RPC_S_*).
            self.disconnected |= code == CO_E_OBJNOTCONNECTED
                || matches!(code.0 as u32, 0x80010000..=0x8001ffff | 0x800706ba..=0x800706bf | 0x8007071c);
        }
        fn optional<T>(&mut self, result: windows::core::Result<T>) -> Option<T> {
            result.inspect_err(|e| self.observe(e)).ok()
        }
    }
    #[test]
    fn only_connection_errors_invalidate_the_worker() {
        use windows::Win32::Foundation::{E_NOINTERFACE, RPC_E_DISCONNECTED};
        let mut status = ComStatus::default();
        status.observe(&E_NOINTERFACE.into());
        assert!(!status.disconnected);
        status.observe(&RPC_E_DISCONNECTED.into());
        assert!(status.disconnected);
    }
    type Request = (UiaQueryMask, Reply);
    pub fn focused_element_with(mask: UiaQueryMask) -> io::Result<FocusedElement> {
        static WORKER: OnceLock<SyncSender<Request>> = OnceLock::new();
        let work = WORKER.get_or_init(|| {
            let (tx, rx) = sync_channel::<Request>(1);
            std::thread::Builder::new()
                .name("margin-uia".into())
                .spawn(move || {
                    let Ok(_mta) = crate::Apartment::enter(COINIT_MULTITHREADED) else {
                        return;
                    };
                    // Created, used and dropped inside this apartment. Reconnect on
                    // the next request rather than doubling a timed-out query.
                    let mut automation: Option<IUIAutomation> = None;
                    while let Ok((mask, reply)) = rx.recv() {
                        let mut status = ComStatus::default();
                        let result = (|| unsafe {
                            let u = match &automation {
                                Some(u) => u,
                                None => automation.insert(CoCreateInstance(
                                    &CUIAutomation,
                                    None,
                                    CLSCTX_INPROC_SERVER,
                                )?),
                            };
                            query(u, mask, &mut status)
                        })()
                        .inspect_err(|e| status.observe(e));
                        if status.disconnected {
                            automation = None;
                        }
                        let _ = reply.send(result.map_err(io::Error::other));
                    }
                })
                .expect("UIA worker");
            tx
        });
        let (tx, rx) = sync_channel(1);
        work.try_send((mask, tx))
            .map_err(|_| io::ErrorKind::WouldBlock)?;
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
    unsafe fn bounds(
        range: &IUIAutomationTextRange,
        status: &mut ComStatus,
    ) -> Option<PhysicalRect> {
        let a = status.optional(range.GetBoundingRectangles())?;
        if a.is_null() {
            return None;
        }
        let result = array_bounds(a);
        let _ = SafeArrayDestroy(a);
        result
    }
    unsafe fn array_bounds(a: *const SAFEARRAY) -> Option<PhysicalRect> {
        if SafeArrayGetDim(a) != 1
            || SafeArrayGetVartype(a).ok()? != VT_R8
            || SafeArrayGetElemsize(a) as usize != size_of::<f64>()
        {
            return None;
        }
        // AccessData points to the first element regardless of the lower bound.
        let count = ((*a).rgsabound[0].cElements as usize).min(4096 * 4);
        let mut data = std::ptr::null_mut();
        SafeArrayAccessData(a, &mut data).ok()?;
        let data = data.cast::<f64>();
        let mut out = None;
        if !data.is_null() && data.is_aligned() {
            // SAFETY: locked contiguous VT_R8 storage; never retain it past UnaccessData.
            let values = std::slice::from_raw_parts(data, count);
            for v in values.as_chunks::<4>().0 {
                let [x, y, w, h] = *v;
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
        }
        SafeArrayUnaccessData(a).ok()?;
        out
    }
    #[test]
    fn array_bounds_respects_lower_bound_skips_invalid_and_unlocks() {
        unsafe {
            let values = [
                -5.,
                12.,
                40.,
                16.,
                f64::NAN,
                0.,
                40.,
                80.,
                -17.,
                28.,
                24.,
                16.,
                1.,
            ];
            let a = SafeArrayCreateVector(VT_R8, -3, values.len() as u32);
            assert!(!a.is_null());
            let mut data = std::ptr::null_mut();
            SafeArrayAccessData(a, &mut data).unwrap();
            values
                .as_ptr()
                .copy_to_nonoverlapping(data.cast(), values.len());
            SafeArrayUnaccessData(a).unwrap();
            assert_eq!(
                array_bounds(a),
                Some(PhysicalRect {
                    left: -17,
                    top: 12,
                    width: 52,
                    height: 32
                })
            );
            SafeArrayDestroy(a).unwrap();
        }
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
    unsafe fn read_selection(
        p: &IUIAutomationTextPattern,
        data: &mut FocusedElement,
        status: &mut ComStatus,
    ) {
        let Some(ranges) = status.optional(p.GetSelection()) else {
            return;
        };
        let mut selection = String::new();
        let mut remaining = 65536;
        for i in 0..status.optional(ranges.Length()).unwrap_or(0).min(256) {
            if remaining <= 0 {
                break;
            }
            let Some(range) = status.optional(ranges.GetElement(i)) else {
                continue;
            };
            let Some(text) = status.optional(range.GetText(remaining)) else {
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
            if let Some(r) = bounds(&range, status) {
                data.selection_rect = Some(union(data.selection_rect, r));
            }
        }
        if !selection.trim().is_empty() {
            data.selected_text = Some(selection.trim().to_owned())
        }
    }
    unsafe fn read_document(
        p: &IUIAutomationTextPattern,
        data: &mut FocusedElement,
        status: &mut ComStatus,
        read_value: bool,
    ) {
        let Some(doc) = status.optional(p.DocumentRange()) else {
            return;
        };
        if let Some(read_only) = status
            .optional(doc.GetAttributeValue(UIA_IsReadOnlyAttributeId))
            .and_then(|flag| bool::try_from(&flag).ok())
        {
            data.is_read_only |= read_only;
            data.has_positive_editable |= !read_only;
        }
        if read_value && data.editable_hint() == Some(true) {
            data.value = status
                .optional(doc.GetText(65537))
                .filter(|s| s.len() <= 65536)
                .map(|s| s.to_string());
        }
    }
    unsafe fn query(
        u: &IUIAutomation,
        mask: UiaQueryMask,
        status: &mut ComStatus,
    ) -> windows::core::Result<FocusedElement> {
        let e = u.GetFocusedElement()?;
        let ty = e.CurrentControlType()?;
        let mut data = FocusedElement {
            is_password: e.CurrentIsPassword()?.as_bool(),
            is_enabled: e.CurrentIsEnabled()?.as_bool(),
            control_type: ty.0,
            is_non_text_control: non_text_control(ty),
            has_positive_editable: ty == UIA_EditControlTypeId,
            class_name: status
                .optional(e.CurrentClassName())
                .unwrap_or_default()
                .to_string(),
            ..Default::default()
        };
        if data.is_password {
            return Ok(data);
        }
        if mask == UiaQueryMask::Commit && (!data.is_enabled || data.is_non_text_control) {
            return Ok(data);
        }
        let text_control = [UIA_EditControlTypeId, UIA_DocumentControlTypeId].contains(&ty);
        let value = if mask == UiaQueryMask::Selection {
            None
        } else {
            status.optional(e.GetCurrentPatternAs::<IUIAutomationValuePattern>(UIA_ValuePatternId))
        };
        if let Some(read_only) = value
            .as_ref()
            .and_then(|v| status.optional(v.CurrentIsReadOnly()))
        {
            data.is_read_only = read_only.as_bool();
            data.has_positive_editable |= !data.is_read_only;
        }
        if mask.value_and_caret() {
            data.caret_rect = crate::foreground::caret_rect();
            if let Some(p) = status
                .optional(e.GetCurrentPatternAs::<IUIAutomationTextPattern2>(UIA_TextPattern2Id))
            {
                let mut active = Default::default();
                if let Some(c) = status.optional(p.GetCaretRange(&mut active)) {
                    if active.as_bool() {
                        data.caret_rect = bounds(&c, status).or(data.caret_rect)
                    }
                }
            }
        }
        let needs_attributes =
            mask != UiaQueryMask::Selection && text_control && !data.is_read_only;
        if mask.selection() || needs_attributes {
            if let Some(p) = status
                .optional(e.GetCurrentPatternAs::<IUIAutomationTextPattern>(UIA_TextPatternId))
            {
                if mask.selection() {
                    read_selection(&p, &mut data, status);
                }
                if needs_attributes {
                    read_document(
                        &p,
                        &mut data,
                        status,
                        mask.value_and_caret() && value.is_none(),
                    );
                }
            }
        }
        data.is_editable = data.editable_hint() == Some(true);
        if let Some(v) = value.filter(|_| mask.value_and_caret() && data.is_editable) {
            data.value = status
                .optional(v.CurrentValue())
                .filter(|s| s.len() <= 65536)
                .map(|s| s.to_string())
        }
        Ok(data)
    }
}
