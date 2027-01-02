//! Physical window geometry, independent of the WebView profile and user settings.
use super::{PhysicalRect, SurfaceId};
use serde::{Deserialize, Serialize};
use std::{
    fs::{self, File},
    io::{self, Write},
    path::{Path, PathBuf},
    sync::atomic::{AtomicU64, Ordering},
    time::{Duration, Instant},
};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WindowBounds {
    pub x: i32,
    pub y: i32,
    pub width: u32,
    pub height: u32,
}

impl WindowBounds {
    fn valid_position(&self) -> bool {
        self.x > -20_000 && self.y > -20_000
    }

    fn usable(&self) -> bool {
        self.valid_position() && self.width > 0 && self.height > 0
    }

    // Prefer the greatest intersection, then the closest work area if disconnected.
    // Widen before arithmetic: the saved coordinates come from an external file.
    fn rank(self, work: PhysicalRect) -> (i64, i128) {
        let overlap = |start: i32, size: u32, origin: i32, span: i32| {
            (i64::from(start) + i64::from(size)).min(i64::from(origin) + i64::from(span))
                - i64::from(start.max(origin))
        };
        let dx = overlap(self.x, self.width, work.left, work.width);
        let dy = overlap(self.y, self.height, work.top, work.height);
        let gap_squared = |d: i64| i128::from(d.min(0)).pow(2);
        (dx.max(0) * dy.max(0), -gap_squared(dx) - gap_squared(dy))
    }
}

pub(super) fn selected_work_area(
    saved: Option<WindowBounds>,
    target: PhysicalRect,
    monitors: &[PhysicalRect],
) -> PhysicalRect {
    saved
        .filter(WindowBounds::usable)
        .and_then(|b| {
            monitors
                .iter()
                .copied()
                .filter(|m| m.width > 0 && m.height > 0)
                .max_by_key(|m| b.rank(*m))
        })
        .unwrap_or(target)
}

pub(super) fn resolve_window_bounds(
    saved: Option<WindowBounds>,
    default_logical: (u32, u32),
    min_logical: (u32, u32),
    target_monitor_work: PhysicalRect,
    scale: f32,
    all_monitors: &[PhysicalRect],
    vertical_bias_pct: i32,
) -> WindowBounds {
    let saved = saved.filter(WindowBounds::usable);
    let work = selected_work_area(saved, target_monitor_work, all_monitors);
    let px = |n: u32| ((n as f32 * scale).round() as u32).max(1);
    let axis = |origin: i32, span: i32, default, min, prior: Option<(i32, u32)>, bias: i32| {
        let limit = span.max(1) as u32;
        let size = prior
            .map_or_else(|| px(default), |(_, n)| n)
            .clamp(px(min).min(limit), limit);
        let room = (limit - size) as i32;
        let pos = match prior {
            Some((pos, _)) => pos.clamp(origin, origin.saturating_add(room)),
            None => origin
                .saturating_add((i64::from(room) * i64::from(bias.clamp(0, 100)) / 100) as i32),
        };
        (pos, size)
    };
    let (x, width) = axis(
        work.left,
        work.width,
        default_logical.0,
        min_logical.0,
        saved.map(|b| (b.x, b.width)),
        50,
    );
    let (y, height) = axis(
        work.top,
        work.height,
        default_logical.1,
        min_logical.1,
        saved.map(|b| (b.y, b.height)),
        vertical_bias_pct,
    );
    WindowBounds {
        x,
        y,
        width,
        height,
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct WindowSize {
    pub width: u32,
    pub height: u32,
}

#[derive(Default, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
struct Saved {
    quick_translate: Option<WindowBounds>,
    studio: Option<WindowBounds>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    result_card_size: Option<WindowSize>,
}

pub(super) struct WindowState {
    path: PathBuf,
    saved: Saved,
    dirty: bool,
    pub(super) flush_at: Option<Instant>,
}

impl WindowState {
    pub(super) fn load(webview_dir: &Path) -> Self {
        let path = webview_dir.with_file_name("window-state.json");
        let saved = fs::read(&path)
            .ok()
            .and_then(|data| serde_json::from_slice(&data).ok())
            .unwrap_or_default();
        Self {
            path,
            saved,
            dirty: false,
            flush_at: None,
        }
    }

    pub(super) fn get(&self, id: SurfaceId) -> Option<WindowBounds> {
        match id {
            SurfaceId::QuickTranslate => self.saved.quick_translate,
            SurfaceId::Studio => self.saved.studio,
            SurfaceId::ResultCard => None,
        }
    }

    pub(super) fn record(&mut self, id: SurfaceId, bounds: WindowBounds) {
        if !bounds.valid_position() || bounds.width < 200 || bounds.height < 200 {
            return;
        }
        let slot = match id {
            SurfaceId::QuickTranslate => &mut self.saved.quick_translate,
            SurfaceId::Studio => &mut self.saved.studio,
            SurfaceId::ResultCard => return,
        };
        if *slot != Some(bounds) {
            *slot = Some(bounds);
            self.mark_dirty();
        }
    }

    pub(super) fn get_card_size(&self) -> Option<WindowSize> {
        self.saved.result_card_size
    }

    pub(super) fn record_card_size(&mut self, size: WindowSize) {
        if size.width >= 200 && size.height >= 200 && self.saved.result_card_size != Some(size) {
            self.saved.result_card_size = Some(size);
            self.mark_dirty();
        }
    }

    fn mark_dirty(&mut self) {
        self.dirty = true;
        self.flush_at = Some(Instant::now() + Duration::from_millis(500));
    }

    pub(super) fn flush(&mut self) {
        // Retry failed writes on the next change, hide or quit, never in a busy loop.
        self.flush_at = None;
        if self.dirty && self.save().is_ok() {
            self.dirty = false;
        }
    }

    fn save(&self) -> io::Result<()> {
        static NEXT: AtomicU64 = AtomicU64::new(0);
        let data = serde_json::to_vec(&self.saved)?;
        fs::create_dir_all(self.path.parent().ok_or(io::ErrorKind::InvalidInput)?)?;
        let tmp = self.path.with_extension(format!(
            "json.tmp.{}.{}",
            std::process::id(),
            NEXT.fetch_add(1, Ordering::Relaxed)
        ));
        let mut file = File::create_new(&tmp)?;
        let result = file.write_all(&data).and_then(|_| file.sync_all());
        drop(file);
        // Same-volume rename replaces the target on Windows without deleting it first.
        let result = result.and_then(|_| fs::rename(&tmp, &self.path));
        if result.is_err() {
            let _ = fs::remove_file(tmp);
        }
        result
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use SurfaceId::{QuickTranslate, ResultCard, Studio};

    const PRIMARY: PhysicalRect = PhysicalRect {
        left: 0,
        top: 40,
        width: 1920,
        height: 1040,
    };
    const LEFT: PhysicalRect = PhysicalRect {
        left: -2560,
        top: -300,
        width: 2560,
        height: 1400,
    };
    const SAVED: WindowBounds = WindowBounds {
        x: -1800,
        y: -100,
        width: 1100,
        height: 620,
    };

    fn quick(
        b: Option<WindowBounds>,
        target: PhysicalRect,
        monitors: &[PhysicalRect],
    ) -> WindowBounds {
        resolve_window_bounds(b, (880, 460), (680, 380), target, 1., monitors, 42)
    }

    #[test]
    fn first_open_centers_on_cursor_monitor_at_its_scale() {
        let monitors = [PRIMARY, LEFT];
        assert_eq!(
            quick(None, PRIMARY, &monitors),
            WindowBounds {
                x: 520,
                y: 283,
                width: 880,
                height: 460
            }
        );
        assert_eq!(
            resolve_window_bounds(None, (960, 640), (860, 560), LEFT, 1.5, &monitors, 48),
            WindowBounds {
                x: -2000,
                y: -89,
                width: 1440,
                height: 960
            }
        );
    }

    #[test]
    fn restore_keeps_physical_pixels_on_the_largest_intersection() {
        let monitors = [LEFT, PRIMARY];
        assert_eq!(quick(Some(SAVED), PRIMARY, &monitors), SAVED);
        let across = WindowBounds {
            x: -700,
            y: 100,
            ..SAVED
        };
        assert_eq!(
            quick(Some(across), PRIMARY, &monitors),
            WindowBounds { x: -1100, ..across }
        );
        let small = WindowBounds {
            width: 300,
            height: 220,
            ..SAVED
        };
        assert_eq!(
            quick(Some(small), PRIMARY, &monitors),
            WindowBounds {
                width: 680,
                height: 380,
                ..SAVED
            }
        );
    }

    #[test]
    fn disconnect_and_shrink_keep_all_edges_visible_even_below_minimum() {
        let right = PhysicalRect {
            left: 1920,
            ..PRIMARY
        };
        assert_eq!(
            quick(Some(SAVED), right, &[PRIMARY, right]),
            WindowBounds {
                x: 0,
                y: 40,
                ..SAVED
            }
        );
        let tiny = PhysicalRect {
            width: 600,
            height: 350,
            ..PRIMARY
        };
        for b in [
            None,
            Some(SAVED),
            Some(WindowBounds {
                x: i32::MAX,
                y: 900,
                width: u32::MAX,
                height: u32::MAX,
            }),
        ] {
            assert_eq!(
                quick(b, tiny, &[]),
                WindowBounds {
                    x: 0,
                    y: 40,
                    width: 600,
                    height: 350
                }
            );
        }
        let corner = WindowBounds {
            x: 1900,
            y: 1000,
            ..SAVED
        };
        assert_eq!(
            quick(Some(corner), PRIMARY, &[PRIMARY]),
            WindowBounds {
                x: 820,
                y: 460,
                ..SAVED
            }
        );
    }

    #[test]
    fn minimized_and_transient_events_do_not_overwrite_normal_bounds() {
        let mut state = WindowState::load(Path::new(env!("OUT_DIR")).join("WebView2").as_path());
        state.record(QuickTranslate, SAVED);
        let due = state.flush_at;
        for b in [
            WindowBounds { x: -32000, ..SAVED },
            WindowBounds { y: -32000, ..SAVED },
            WindowBounds { width: 0, ..SAVED },
        ] {
            state.record(QuickTranslate, b);
            assert_eq!(
                quick(Some(b), PRIMARY, &[LEFT, PRIMARY]),
                quick(None, PRIMARY, &[])
            );
        }
        state.record(
            QuickTranslate,
            WindowBounds {
                height: 199,
                ..SAVED
            },
        );
        state.record(ResultCard, SAVED);
        assert_eq!(state.get(ResultCard), None);
        assert_eq!(state.get(QuickTranslate), Some(SAVED));
        assert_eq!(state.flush_at, due);
    }

    #[test]
    fn card_roundtrip_saves_size_only_and_preserves_existing_bounds() {
        let root = std::env::temp_dir().join(format!("margin-card-{}", std::process::id()));
        let profile = root.join("WebView2");
        let mut state = WindowState::load(&profile);
        let studio = WindowBounds { x: 120, ..SAVED };
        state.record(QuickTranslate, SAVED);
        state.record(Studio, studio);
        state.flush();
        let mut state = WindowState::load(&profile);
        assert_eq!(state.get_card_size(), None);
        let card = WindowSize {
            width: 610,
            height: 420,
        };
        state.record_card_size(card);
        state.record_card_size(WindowSize { width: 199, ..card });
        state.record_card_size(WindowSize { height: 0, ..card });
        state.flush();
        let json: serde_json::Value =
            serde_json::from_slice(&fs::read(&state.path).unwrap()).unwrap();
        assert_eq!(
            json["resultCardSize"],
            serde_json::json!({"width":610,"height":420})
        );
        let restored = WindowState::load(&profile);
        assert_eq!(restored.get_card_size(), Some(card));
        assert_eq!(restored.get(QuickTranslate), Some(SAVED));
        assert_eq!(restored.get(Studio), Some(studio));
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn atomic_roundtrip_replaces_only_the_sibling_json() {
        let root = std::env::temp_dir().join(format!(
            "margin-bounds-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        let profile = root.join("WebView2");
        let mut state = WindowState::load(&profile);
        assert_eq!(state.get(QuickTranslate), None);
        state.record(QuickTranslate, SAVED);
        assert!(state.flush_at.is_some());
        state.flush();
        assert!(!state.dirty && state.flush_at.is_none());
        let studio = WindowBounds {
            x: 250,
            y: 300,
            ..SAVED
        };
        state.record(Studio, studio);
        let path = root.join("window-state.json");
        #[cfg(windows)]
        {
            use std::os::windows::fs::OpenOptionsExt;
            // A sharing violation during replacement must retain the previous JSON.
            let lock = File::options()
                .read(true)
                .share_mode(0)
                .open(&path)
                .unwrap();
            state.flush();
            drop(lock);
            assert!(state.dirty && state.flush_at.is_none());
            let prior = WindowState::load(&profile);
            assert_eq!(prior.get(QuickTranslate), Some(SAVED));
            assert_eq!(prior.get(Studio), None);
            assert_eq!(fs::read_dir(&root).unwrap().count(), 1);
        }
        state.flush();
        let json: serde_json::Value = serde_json::from_slice(&fs::read(&path).unwrap()).unwrap();
        assert_eq!(json["quickTranslate"]["x"], SAVED.x);
        assert_eq!(json["studio"]["y"], studio.y);
        assert_eq!(fs::read_dir(&root).unwrap().count(), 1);
        let restored = WindowState::load(&profile);
        assert_eq!(restored.get(QuickTranslate), Some(SAVED));
        assert_eq!(restored.get(Studio), Some(studio));
        fs::write(&path, b"{").unwrap();
        assert_eq!(WindowState::load(&profile).get(Studio), None);
        fs::remove_dir_all(root).unwrap();
    }
}
