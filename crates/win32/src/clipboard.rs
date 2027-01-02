//! All clipboard transactions run serially on one STA with its own clipboard owner.
use std::io;
pub const DEFAULT_SETTLE_MS: u64 = 280;
#[derive(Clone)]
pub struct ClipboardSnapshot {
    pub sequence: u32,
    pub formats: Vec<(u32, Vec<u8>)>,
    pub has_uncloned_formats: bool,
}
#[derive(Clone, PartialEq, Eq)]
pub enum ClipboardContent {
    Text(String),
    Png(Vec<u8>),
    Empty,
}
#[cfg(not(windows))]
mod platform {
    use super::*;
    pub fn snapshot_clipboard() -> io::Result<ClipboardSnapshot> {
        crate::unsupported()
    }
    pub fn read_clipboard_text_or_png() -> io::Result<ClipboardContent> {
        crate::unsupported()
    }
    pub fn extract_selection_via_copy(_: isize) -> io::Result<String> {
        crate::unsupported()
    }
    pub fn extract_input_via_copy(
        _: isize,
        _: impl Fn() -> bool + Send + 'static,
    ) -> io::Result<String> {
        crate::unsupported()
    }
    pub fn safe_input_replace(
        _: &str,
        _: isize,
        _: u64,
        _: impl Fn() -> bool + Send + 'static,
    ) -> io::Result<()> {
        crate::unsupported()
    }
    pub fn copy_text(_: &str) -> io::Result<()> {
        crate::unsupported()
    }
}
pub use platform::*;
#[cfg(windows)]
mod platform {
    use super::*;
    use crate::{hooks::SyntheticInputScope, wide};
    use std::{
        ptr::{null, null_mut},
        sync::{
            mpsc::{sync_channel, SyncSender},
            OnceLock,
        },
        thread,
        time::{Duration, Instant},
    };
    use windows_sys::Win32::{
        Foundation::*,
        System::{DataExchange::*, Memory::*},
        UI::{Input::KeyboardAndMouse::*, WindowsAndMessaging::*},
    };
    const UNICODE: u32 = 13;
    const DIB: u32 = 8;
    const DIBV5: u32 = 17;
    const HDROP: u32 = 15;
    const MAX: usize = 128 * 1024 * 1024;
    type Job = Box<dyn FnOnce(HWND) + Send>;
    fn worker<T: Send + 'static>(
        f: impl FnOnce(HWND) -> io::Result<T> + Send + 'static,
    ) -> io::Result<T> {
        const RUN_JOB: u32 = WM_APP + 1;
        static QUEUE: OnceLock<(SyncSender<Job>, u32)> = OnceLock::new();
        let queue = QUEUE.get_or_init(|| {
            let (tx, rx) = sync_channel::<Job>(8);
            let (ready, started) = sync_channel(1);
            thread::Builder::new()
                .name("margin-clipboard".into())
                .spawn(move || unsafe {
                    let Ok(_sta) = crate::Apartment::enter(
                        windows::Win32::System::Com::COINIT_APARTMENTTHREADED,
                    ) else {
                        return;
                    };
                    let owner = CreateWindowExW(
                        0,
                        wide("STATIC").as_ptr(),
                        null(),
                        0,
                        0,
                        0,
                        0,
                        0,
                        HWND_MESSAGE,
                        null_mut(),
                        null_mut(),
                        null(),
                    );
                    if owner.is_null() {
                        return;
                    }
                    // Pump WM_DESTROYCLIPBOARD even when idle. Other apps can synchronously
                    // message our owner window while taking ownership of the clipboard.
                    let _ = ready.send(windows_sys::Win32::System::Threading::GetCurrentThreadId());
                    let mut msg = std::mem::zeroed();
                    while GetMessageW(&mut msg, null_mut(), 0, 0) > 0 {
                        if msg.hwnd.is_null() && msg.message == RUN_JOB {
                            if let Ok(job) = rx.try_recv() {
                                job(owner);
                            }
                        } else {
                            TranslateMessage(&msg);
                            DispatchMessageW(&msg);
                        }
                    }
                    DestroyWindow(owner);
                })
                .expect("clipboard STA");
            (tx, started.recv().unwrap_or(0))
        });
        if queue.1 == 0 {
            return Err(io::ErrorKind::BrokenPipe.into());
        }
        let (tx, rx) = sync_channel(1);
        queue
            .0
            .try_send(Box::new(move |h| {
                let _ = tx.send(f(h));
            }))
            .map_err(|_| io::ErrorKind::WouldBlock)?;
        if unsafe { PostThreadMessageW(queue.1, RUN_JOB, 0, 0) } == 0 {
            return Err(io::Error::last_os_error());
        }
        rx.recv().map_err(io::Error::other)?
    }
    fn sleep(ms: u64) {
        // Dispatch synchronous owner messages while Qt or Electron is consuming the paste.
        let deadline = Instant::now() + Duration::from_millis(ms);
        unsafe {
            let mut msg = std::mem::zeroed();
            while Instant::now() < deadline {
                let remaining = deadline
                    .saturating_duration_since(Instant::now())
                    .as_millis()
                    .max(1) as u32;
                if MsgWaitForMultipleObjects(0, null(), 0, remaining, QS_SENDMESSAGE)
                    != WAIT_OBJECT_0
                {
                    break;
                }
                PeekMessageW(&mut msg, null_mut(), 0, 0, PM_NOREMOVE);
            }
        }
    }
    fn format(name: &str) -> u32 {
        unsafe { RegisterClipboardFormatW(wide(name).as_ptr()) }
    }
    fn seq() -> u32 {
        unsafe { GetClipboardSequenceNumber() }
    }
    fn markers() -> [u32; 3] {
        [
            "ExcludeClipboardContentFromMonitorProcessing",
            "CanIncludeInClipboardHistory",
            "CanUploadToCloudClipboard",
        ]
        .map(format)
    }
    // Exclusion and viewer-ignore are presence markers, even on delayed-rendering
    // clipboards. History/cloud flags are DWORDs: only an explicit 1 opts in.
    fn protected(available: impl Fn(u32) -> bool, read: impl Fn(u32) -> Option<Vec<u8>>) -> bool {
        let [exclude, history, cloud] = markers();
        let ignore = format("Clipboard Viewer Ignore");
        [exclude, ignore]
            .into_iter()
            .any(|id| id == 0 || available(id))
            || [history, cloud].into_iter().any(|id| {
                id == 0
                    || (available(id)
                        && read(id).as_deref().and_then(|b| b.get(..4))
                            != Some(&1u32.to_le_bytes()))
            })
    }
    struct Open;
    impl Drop for Open {
        fn drop(&mut self) {
            unsafe {
                CloseClipboard();
            }
        }
    }
    impl Open {
        fn new(h: HWND) -> io::Result<Self> {
            for attempt in 0..=15 {
                if attempt != 0 {
                    sleep(12);
                }
                if unsafe { OpenClipboard(h) } != 0 {
                    return Ok(Self);
                }
            }
            Err(io::ErrorKind::WouldBlock.into())
        }
        fn read(&self, id: u32) -> Option<Vec<u8>> {
            unsafe {
                if id == 0 || IsClipboardFormatAvailable(id) == 0 {
                    return None;
                }
                let mem = GetClipboardData(id);
                if mem.is_null() {
                    return None;
                }
                let n = GlobalSize(mem);
                if !(1..=MAX).contains(&n) {
                    return None;
                }
                let ptr = GlobalLock(mem);
                if ptr.is_null() {
                    return None;
                }
                let bytes = std::slice::from_raw_parts(ptr.cast(), n).to_vec();
                GlobalUnlock(mem);
                Some(bytes)
            }
        }
        fn snapshot(&self) -> io::Result<ClipboardSnapshot> {
            let mut id = 0;
            Self::snapshot_with(
                || unsafe {
                    SetLastError(0);
                    id = EnumClipboardFormats(id);
                    if id == 0 && GetLastError() != 0 {
                        return Err(io::Error::last_os_error());
                    }
                    Ok((id != 0).then_some(id))
                },
                |id| self.read(id),
            )
        }
        fn snapshot_with(
            mut next: impl FnMut() -> io::Result<Option<u32>>,
            read: impl Fn(u32) -> Option<Vec<u8>>,
        ) -> io::Result<ClipboardSnapshot> {
            let allowed = [
                UNICODE,
                1,
                DIB,
                DIBV5,
                HDROP,
                format("PNG"),
                format("HTML Format"),
                format("Rich Text Format"),
                format("Preferred DropEffect"),
            ];
            let markers = markers();
            let mut formats = vec![];
            let mut unknown = false;
            let mut had_user_format = false;
            let mut total = 0;
            while let Some(id) = next()? {
                if markers.contains(&id) {
                    continue;
                }
                had_user_format = true;
                if allowed.contains(&id) {
                    // A delayed or oversized companion must not invalidate a usable snapshot.
                    let Some(data) = read(id) else {
                        unknown = true;
                        continue;
                    };
                    total += data.len();
                    if total > MAX * 2 {
                        return Err(io::ErrorKind::FileTooLarge.into());
                    }
                    formats.push((id, data));
                } else if !matches!(id, 2 | 7 | 16) {
                    unknown = true;
                }
            }
            if formats.is_empty() && had_user_format {
                return Err(io::ErrorKind::Unsupported.into());
            }
            Ok(ClipboardSnapshot {
                sequence: seq(),
                formats,
                has_uncloned_formats: unknown,
            })
        }
        fn empty(&self) -> io::Result<()> {
            if unsafe { EmptyClipboard() } == 0 {
                return Err(io::Error::last_os_error());
            }
            Ok(())
        }
        fn put(&self, id: u32, data: &[u8]) -> io::Result<()> {
            unsafe {
                if id == 0 {
                    return Err(io::ErrorKind::InvalidInput.into());
                }
                let h = GlobalAlloc(GMEM_MOVEABLE | GMEM_ZEROINIT, data.len());
                if h.is_null() {
                    return Err(io::Error::last_os_error());
                }
                let ptr = GlobalLock(h);
                if !ptr.is_null() {
                    std::ptr::copy_nonoverlapping(data.as_ptr(), ptr.cast(), data.len());
                    GlobalUnlock(h);
                    if !SetClipboardData(id, h).is_null() {
                        return Ok(());
                    }
                }
                let e = io::Error::last_os_error();
                GlobalFree(h);
                Err(e)
            }
        }
        fn stamp(&self) -> io::Result<()> {
            for (fmt, v) in markers().into_iter().zip([1u32, 0, 0]) {
                self.put(fmt, &v.to_le_bytes())?
            }
            Ok(())
        }
        fn text(&self) -> Option<String> {
            let b = self.read(UNICODE)?;
            let units: Vec<_> = b
                .as_chunks::<2>()
                .0
                .iter()
                .map(|p| u16::from_le_bytes([p[0], p[1]]))
                .take_while(|v| *v != 0)
                .collect();
            Some(String::from_utf16_lossy(&units))
        }
        fn restore(&self, s: &ClipboardSnapshot) -> io::Result<()> {
            self.empty()?;
            if s.formats.is_empty() {
                return Ok(());
            }
            let mut result = self.stamp();
            for (id, data) in &s.formats {
                result = result.and(self.put(*id, data));
            }
            result
        }
    }
    fn encode(text: &str) -> io::Result<Vec<u8>> {
        if text.is_empty() || text.contains('\0') {
            return Err(io::ErrorKind::InvalidInput.into());
        }
        Ok(text
            .encode_utf16()
            .chain([0])
            .flat_map(u16::to_le_bytes)
            .collect())
    }
    pub fn copy_text(text: &str) -> io::Result<()> {
        let bytes = encode(text)?;
        worker(move |h| {
            let c = Open::new(h)?;
            c.empty()?;
            c.put(UNICODE, &bytes)
        })
    }
    fn closed_snapshot(owner: HWND) -> io::Result<ClipboardSnapshot> {
        let c = Open::new(owner)?;
        let mut snap = c.snapshot()?;
        let source = unsafe { GetClipboardOwner() };
        drop(c);
        snap.sequence = seq();
        if unsafe { GetClipboardOwner() } != source {
            return Err(io::ErrorKind::Interrupted.into());
        }
        Ok(snap)
    }
    pub fn snapshot_clipboard() -> io::Result<ClipboardSnapshot> {
        worker(closed_snapshot)
    }
    pub fn read_clipboard_text_or_png() -> io::Result<ClipboardContent> {
        worker(|h| {
            let c = Open::new(h)?;
            // Check while holding the same OpenClipboard lock as the payload read.
            if protected(
                |id| unsafe { IsClipboardFormatAvailable(id) != 0 },
                |id| c.read(id),
            ) {
                return Ok(ClipboardContent::Empty);
            }
            if let Some(s) = c.text().filter(|s| !s.trim().is_empty()) {
                return Ok(ClipboardContent::Text(s));
            }
            if let Some(p) = c
                .read(format("PNG"))
                .filter(|b| b.starts_with(b"\x89PNG\r\n\x1a\n"))
            {
                return Ok(ClipboardContent::Png(p));
            }
            let dib = c.read(DIB).or_else(|| c.read(DIBV5));
            drop(c);
            Ok(dib
                .and_then(|b| dib_png(&b))
                .map_or(ClipboardContent::Empty, ClipboardContent::Png))
        })
    }
    fn dib_png(b: &[u8]) -> Option<Vec<u8>> {
        let read = |i: usize| Some(i32::from_le_bytes(b.get(i..i + 4)?.try_into().ok()?));
        let (header, w, h, compression) = (read(0)?, read(4)?, read(8)?, read(16)?);
        let bits = u16::from_le_bytes(b.get(14..16)?.try_into().ok()?);
        if !(40..=124).contains(&header)
            || !matches!(bits, 24 | 32)
            || !matches!(compression, 0 | 3)
            || w <= 0
            || h == 0
        {
            return None;
        }
        let (width, height, step) = (w as usize, h.unsigned_abs() as usize, bits as usize / 8);
        let stride = (width * step + 3) & !3;
        let start = header as usize
            + if compression == 3 && header == 40 {
                12
            } else {
                0
            };
        let pixels = b.get(start..start.checked_add(stride.checked_mul(height)?)?)?;
        let mut rgb = Vec::with_capacity(width * height * 3);
        for y in 0..height {
            let row = if h > 0 { height - 1 - y } else { y };
            for p in pixels[row * stride..row * stride + width * step].chunks_exact(step) {
                rgb.extend([p[2], p[1], p[0]])
            }
        }
        let mut out = vec![];
        let mut enc = png::Encoder::new(&mut out, width as _, height as _);
        enc.set_color(png::ColorType::Rgb);
        enc.write_header().ok()?.write_image_data(&rgb).ok()?;
        Some(out)
    }
    fn check(hwnd: isize) -> io::Result<()> {
        if hwnd == 0 || unsafe { GetForegroundWindow() } as isize != hwnd {
            return Err(io::ErrorKind::PermissionDenied.into());
        }
        Ok(())
    }
    fn key(vk: u16, up: bool) -> INPUT {
        INPUT {
            r#type: INPUT_KEYBOARD,
            Anonymous: INPUT_0 {
                ki: KEYBDINPUT {
                    wVk: vk,
                    dwFlags: if up { KEYEVENTF_KEYUP } else { 0 },
                    ..unsafe { std::mem::zeroed() }
                },
            },
        }
    }
    fn send(events: &[INPUT]) -> io::Result<()> {
        let _scope = SyntheticInputScope::enter();
        if unsafe { SendInput(events.len() as _, events.as_ptr(), size_of::<INPUT>() as _) }
            != events.len() as u32
        {
            return Err(io::Error::other("SendInput incomplete"));
        }
        Ok(())
    }
    fn held(vk: u16) -> bool {
        unsafe { GetAsyncKeyState(vk as i32) < 0 }
    }
    fn modifiers() -> bool {
        [VK_MENU, VK_CONTROL, VK_SHIFT, VK_LWIN, VK_RWIN]
            .into_iter()
            .any(held)
    }
    fn check_cancel(cancelled: &dyn Fn() -> bool) -> io::Result<()> {
        if cancelled() {
            return Err(io::ErrorKind::Interrupted.into());
        }
        Ok(())
    }
    fn prepare(hwnd: isize, cancelled: &dyn Fn() -> bool) -> io::Result<()> {
        check_cancel(cancelled)?;
        check(hwnd)?;
        let fg = crate::foreground::snapshot();
        if fg.hwnd != hwnd || fg.unsafe_for_chords() {
            return Err(io::ErrorKind::PermissionDenied.into());
        }
        if held(VK_MENU) {
            check_cancel(cancelled)?;
            send(&[key(0xe8, false), key(0xe8, true)])?;
        }
        wait_modifiers(cancelled, modifiers)?;
        check(hwnd)
    }
    fn wait_modifiers(cancelled: &dyn Fn() -> bool, held: impl Fn() -> bool) -> io::Result<()> {
        let start = Instant::now();
        while held() {
            check_cancel(cancelled)?;
            if start.elapsed() > Duration::from_millis(900) {
                return Err(io::ErrorKind::TimedOut.into());
            }
            sleep(8)
        }
        check_cancel(cancelled)
    }
    fn chord(hwnd: isize, letter: u16, cancelled: &dyn Fn() -> bool) -> io::Result<()> {
        check(hwnd)?;
        if modifiers() {
            return Err(io::ErrorKind::Interrupted.into());
        }
        send_chord(letter, cancelled, send)
    }
    fn send_chord(
        letter: u16,
        cancelled: &dyn Fn() -> bool,
        emit: impl FnOnce(&[INPUT]) -> io::Result<()>,
    ) -> io::Result<()> {
        let events = [
            key(VK_CONTROL, false),
            key(letter, false),
            key(letter, true),
            key(VK_CONTROL, true),
        ];
        check_cancel(cancelled)?;
        emit(&events)
    }
    pub fn extract_selection_via_copy(hwnd: isize) -> io::Result<String> {
        extract(hwnd, false, || false)
    }
    pub fn extract_input_via_copy(
        hwnd: isize,
        cancelled: impl Fn() -> bool + Send + 'static,
    ) -> io::Result<String> {
        extract(hwnd, true, cancelled)
    }
    fn extract(
        hwnd: isize,
        all: bool,
        cancelled: impl Fn() -> bool + Send + 'static,
    ) -> io::Result<String> {
        worker(move |owner| {
            prepare(hwnd, &cancelled)?;
            let snap = closed_snapshot(owner)?;
            if !all && snap.has_uncloned_formats {
                return Err(io::ErrorKind::Unsupported.into());
            }
            if all {
                chord(hwnd, VK_A, &cancelled)?;
                sleep(20)
            }
            if seq() != snap.sequence {
                return Err(io::ErrorKind::Interrupted.into());
            }
            chord(hwnd, VK_C, &cancelled)?;
            for _ in 0..40 {
                sleep(8);
                let current = seq();
                if current == snap.sequence {
                    continue;
                }
                let c = Open::new(owner)?;
                // Never consume or overwrite a concurrent copy made by another process.
                let (mut source, mut target) = (0, 0);
                unsafe {
                    GetWindowThreadProcessId(GetClipboardOwner(), &mut source);
                    GetWindowThreadProcessId(hwnd as _, &mut target);
                }
                if current != seq() || source == 0 || source != target {
                    return Err(io::ErrorKind::Interrupted.into());
                }
                let text = c.text();
                c.restore(&snap)?;
                drop(c);
                check(hwnd)?;
                return text.ok_or(io::ErrorKind::NotFound.into());
            }
            Err(io::ErrorKind::TimedOut.into())
        })
    }
    struct Restore {
        owner: HWND,
        expected: u32,
        snap: Option<ClipboardSnapshot>,
    }
    impl Restore {
        fn stage(c: Open, owner: HWND, snap: ClipboardSnapshot, bytes: &[u8]) -> io::Result<Self> {
            c.empty()?;
            if let Err(e) = c.stamp().and_then(|_| c.put(UNICODE, bytes)) {
                c.restore(&snap)?;
                return Err(e);
            }
            // CloseClipboard can synthesize companion text formats and advance the sequence.
            drop(c);
            let expected = seq();
            // A new owner may already have copied something in the close/read gap.
            if unsafe { GetClipboardOwner() } != owner {
                return Err(io::ErrorKind::Interrupted.into());
            }
            Ok(Self {
                owner,
                expected,
                snap: Some(snap),
            })
        }
        fn finish(&mut self) -> io::Result<()> {
            if let Some(s) = self.snap.as_ref() {
                let c = Open::new(self.owner)?;
                if seq() == self.expected {
                    c.restore(s)?
                }
                self.snap = None;
            }
            Ok(())
        }
    }
    impl Drop for Restore {
        fn drop(&mut self) {
            let _ = self.finish();
        }
    }
    pub fn safe_input_replace(
        translated_text: &str,
        expected_hwnd: isize,
        settle_ms: u64,
        cancelled: impl Fn() -> bool + Send + 'static,
    ) -> io::Result<()> {
        let bytes = encode(translated_text)?;
        worker(move |owner| {
            prepare(expected_hwnd, &cancelled)?;
            let c = Open::new(owner)?;
            let snap = c.snapshot()?;
            check(expected_hwnd)?;
            check_cancel(&cancelled)?;
            let mut guard = Restore::stage(c, owner, snap, &bytes)?;
            // Any early return after staging (including cancellation) drops Restore.
            chord(expected_hwnd, VK_A, &cancelled)?;
            sleep(20);
            if seq() != guard.expected {
                return Err(io::ErrorKind::Interrupted.into());
            }
            chord(expected_hwnd, VK_V, &cancelled)?;
            sleep(settle_ms.min(5000));
            // The paste has already been sent. A busy clipboard must not turn it into a failure.
            let _ = guard.finish();
            Ok(())
        })
    }
    #[cfg(test)]
    mod tests {
        use super::*;
        #[test]
        #[ignore = "Requires an isolated Windows session with an empty clipboard"]
        fn staged_sequence_is_stable_after_close_and_restore_clears_the_probe() {
            let (expected, after_close, settled, restored) = worker(|owner| {
                let c = Open::new(owner)?;
                // Never modify an occupied clipboard, even when explicitly run.
                if unsafe { CountClipboardFormats() } != 0 {
                    return Err(io::Error::other("probe requires an empty clipboard"));
                }
                let snap = c.snapshot()?;
                let mut guard = Restore::stage(c, owner, snap, &encode("probe")?)?;
                let after_close = seq();
                sleep(20);
                let settled = seq();
                guard.finish()?;
                let _c = Open::new(owner)?;
                Ok((guard.expected, after_close, settled, unsafe {
                    CountClipboardFormats()
                }))
            })
            .unwrap();
            assert_eq!(expected, after_close);
            assert_eq!(settled, after_close);
            assert_eq!(restored, 0);
        }
        #[test]
        fn snapshot_distinguishes_empty_marker_only_and_exotic() {
            for ids in [vec![], markers().to_vec()] {
                let mut ids = ids.into_iter();
                let snap = Open::snapshot_with(|| Ok(ids.next()), |_| unreachable!()).unwrap();
                assert!(snap.formats.is_empty() && !snap.has_uncloned_formats);
            }
            for id in [format("Object Descriptor"), UNICODE] {
                let mut ids = markers().into_iter().chain([id]);
                let err = Open::snapshot_with(|| Ok(ids.next()), |_| None)
                    .err()
                    .unwrap();
                assert_eq!(err.kind(), io::ErrorKind::Unsupported);
            }
        }
        #[test]
        fn snapshot_keeps_text_and_images_despite_unreadable_secondary() {
            for id in [UNICODE, format("PNG"), DIB, DIBV5, format("HTML Format")] {
                let mut ids = [format("Rich Text Format"), id, 2].into_iter();
                let snap =
                    Open::snapshot_with(|| Ok(ids.next()), |n| (n == id).then_some(vec![1, 2]))
                        .unwrap();
                assert!(snap.has_uncloned_formats);
                assert_eq!(snap.formats, [(id, vec![1, 2])]);
            }
        }
        #[test]
        fn sta_jobs_have_one_owner_and_reject_stale_target() {
            let a = worker(|owner| Ok(owner as usize)).unwrap();
            assert_ne!(a, 0);
            assert_eq!(a, worker(|owner| Ok(owner as usize)).unwrap());
            assert_eq!(
                safe_input_replace("test", 0, 0, || false)
                    .unwrap_err()
                    .kind(),
                io::ErrorKind::PermissionDenied
            );
            assert_eq!(
                extract_selection_via_copy(0).unwrap_err().kind(),
                io::ErrorKind::PermissionDenied
            );
        }
        #[test]
        fn privacy_markers_block_before_payload_access() {
            for name in [
                "ExcludeClipboardContentFromMonitorProcessing",
                "Clipboard Viewer Ignore",
            ] {
                let marker = format(name);
                assert!(protected(
                    |id| id == marker,
                    |_| panic!("must not render data")
                ));
            }
            for name in ["CanIncludeInClipboardHistory", "CanUploadToCloudClipboard"] {
                let marker = format(name);
                let present = |id| id == marker;
                assert!(protected(present, |_| None));
                assert!(protected(present, |_| Some(vec![0; 4])));
                assert!(!protected(present, |_| Some(1u32.to_le_bytes().to_vec())));
            }
            assert!(!protected(|_| false, |_| unreachable!()));
        }
        #[test]
        fn cancellation_interrupts_modifier_wait_and_queued_replacement() {
            let polls = std::cell::Cell::new(0);
            let held = || {
                polls.set(polls.get() + 1);
                true
            };
            assert_eq!(
                wait_modifiers(&|| polls.get() == 2, held)
                    .unwrap_err()
                    .kind(),
                io::ErrorKind::Interrupted
            );
            assert_eq!(polls.get(), 2);
            assert_eq!(
                safe_input_replace("test", 0, 0, || true)
                    .unwrap_err()
                    .kind(),
                io::ErrorKind::Interrupted
            );
        }
        #[test]
        fn cancellation_after_select_all_prevents_paste() {
            let stopped = std::cell::Cell::new(false);
            let cancelled = || stopped.get();
            send_chord(VK_A, &cancelled, |_| {
                stopped.set(true);
                Ok(())
            })
            .unwrap();
            for key in [VK_V, VK_A] {
                let error = send_chord(key, &cancelled, |_| panic!("cancelled chord was emitted"))
                    .unwrap_err();
                assert_eq!(error.kind(), io::ErrorKind::Interrupted);
            }
        }
        #[test]
        fn dib_rows_and_padding() {
            let mut b = vec![0; 40];
            b[0] = 40;
            b[4] = 1;
            b[8] = 2;
            b[14] = 24;
            b.extend([1, 2, 3, 0, 4, 5, 6, 0]);
            let bytes = dib_png(&b).unwrap();
            let mut r = png::Decoder::new(&bytes[..]).read_info().unwrap();
            let mut out = [0; 6];
            r.next_frame(&mut out).unwrap();
            assert_eq!(out, [6, 5, 4, 3, 2, 1]);
            assert!(dib_png(&b[..46]).is_none())
        }
    }
}
