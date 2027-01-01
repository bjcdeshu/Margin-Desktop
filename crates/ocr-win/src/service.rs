//! One owner for all native state, with a bounded queue and idle resource release.
use crate::{paddle::PaddleOcrEngine, unavailable, winrt_ocr};
use margin_contract::{ErrorCode, MarginError};
use std::{
    sync::{
        atomic::{AtomicU64, Ordering},
        mpsc::{self, RecvTimeoutError, SyncSender},
        Arc, Mutex,
    },
    thread::{self, JoinHandle},
    time::{Duration, Instant},
};
pub const DEFAULT_IDLE_SECS: u64 = 240;
const PADDLE: &str = "PP-OCRv6";
const WINRT: &str = "Windows.Media.Ocr";
#[derive(Clone, Debug)]
pub struct OcrOutput {
    pub text: String,
    pub engine_label: String,
    pub elapsed_ms: u64,
}
type Output = Result<OcrOutput, MarginError>;
struct Job {
    png: Vec<u8>,
    generation: u64,
    reply: mpsc::Sender<Output>,
}
struct Shared {
    generation: AtomicU64,
    status: Mutex<(String, bool)>,
}
pub struct OcrWorker {
    send: Option<SyncSender<Job>>,
    thread: Option<JoinHandle<()>>,
    shared: Arc<Shared>,
}
impl Default for OcrWorker {
    fn default() -> Self {
        Self::new(DEFAULT_IDLE_SECS)
    }
}
fn cancelled() -> MarginError {
    MarginError::new(ErrorCode::Cancelled, "OCR cancelled")
}
impl OcrWorker {
    pub fn new(idle_secs: u64) -> Self {
        let (send, recv) = mpsc::sync_channel::<Job>(1);
        let shared = Arc::new(Shared {
            generation: AtomicU64::new(0),
            status: Mutex::new((
                if crate::paddle::discover().is_some() {
                    PADDLE
                } else {
                    WINRT
                }
                .into(),
                false,
            )),
        });
        let state = shared.clone();
        let thread = thread::Builder::new()
            .name("margin-ocr".into())
            .spawn(move || {
                let mut engine = PaddleOcrEngine::new();
                let idle = Duration::from_secs(idle_secs);
                loop {
                    let job = if engine.is_loaded() {
                        match recv.recv_timeout(idle) {
                            Ok(job) => job,
                            Err(RecvTimeoutError::Disconnected) => break,
                            Err(RecvTimeoutError::Timeout) => {
                                engine.unload_sessions();
                                state.status.lock().unwrap().1 = false;
                                continue;
                            }
                        }
                    } else {
                        let Ok(job) = recv.recv() else { break };
                        job
                    };
                    let cancel = || job.generation != state.generation.load(Ordering::Acquire);
                    if cancel() {
                        let _ = job.reply.send(Err(cancelled()));
                        continue;
                    }
                    let start = Instant::now();
                    let paddle = engine.recognize_checked(&job.png, &cancel);
                    let (label, text) =
                        if cancel() || paddle.as_ref().is_ok_and(|s| !s.trim().is_empty()) {
                            (PADDLE, paddle)
                        } else {
                            match winrt_ocr::recognize_png(&job.png) {
                                Err(_) if paddle.is_ok() => (PADDLE, paddle),
                                result => (WINRT, result),
                            }
                        };
                    *state.status.lock().unwrap() = (label.into(), engine.is_loaded());
                    let output = if cancel() {
                        Err(cancelled())
                    } else {
                        text.map(|text| OcrOutput {
                            text,
                            engine_label: label.into(),
                            elapsed_ms: start.elapsed().as_millis() as u64,
                        })
                    };
                    let _ = job.reply.send(output);
                }
            })
            .ok();
        Self {
            send: Some(send),
            thread,
            shared,
        }
    }
    pub fn cancel(&self) {
        self.shared.generation.fetch_add(1, Ordering::AcqRel);
    }
    pub fn status(&self) -> (String, bool) {
        self.shared.status.lock().unwrap().clone()
    }
    pub fn recognize_png(&self, png: &[u8]) -> Output {
        if !png.starts_with(b"\x89PNG\r\n\x1a\n") || png.len() > 128 * 1024 * 1024 {
            return Err(unavailable("Invalid PNG"));
        }
        let (reply, rx) = mpsc::channel();
        let generation = self.shared.generation.load(Ordering::Acquire);
        self.send
            .as_ref()
            .unwrap()
            .send(Job {
                generation,
                reply,
                png: png.into(),
            })
            .map_err(|_| unavailable("OCR worker stopped"))?;
        let result = rx.recv().map_err(|_| unavailable("OCR worker stopped"))?;
        if self.shared.generation.load(Ordering::Acquire) != generation {
            return Err(cancelled());
        }
        result
    }
}
impl Drop for OcrWorker {
    fn drop(&mut self) {
        self.cancel();
        self.send.take();
        if let Some(t) = self.thread.take() {
            let _ = t.join();
        }
    }
}
#[cfg(test)]
pub(crate) mod tests {
    use super::*;
    #[test]
    fn stale_job_is_cancelled_before_decode() {
        let worker = OcrWorker::default();
        let (reply, rx) = mpsc::channel();
        let generation = worker.shared.generation.load(Ordering::Acquire);
        worker.cancel();
        worker
            .send
            .as_ref()
            .unwrap()
            .send(Job {
                png: vec![],
                generation,
                reply,
            })
            .unwrap();
        assert_eq!(rx.recv().unwrap().unwrap_err().code, ErrorCode::Cancelled);
    }
    #[test]
    fn invalid() {
        let w = OcrWorker::default();
        w.cancel();
        assert!(w.recognize_png(b"bad").is_err());
        assert!(!w.status().1)
    }
    // Simple enlarged 5x7 bitmap lettering: no fonts, GDI, clipboard or files.
    #[cfg(windows)]
    pub fn png() -> Vec<u8> {
        render(7, 360, 80)
    }
    #[cfg(windows)]
    pub fn render(scale: usize, w: usize, h: usize) -> Vec<u8> {
        let mut data = vec![255u8; w * h];
        let glyphs = [
            [31, 4, 4, 4, 4, 4, 4],
            [31, 16, 16, 30, 16, 16, 31],
            [15, 16, 16, 14, 1, 1, 30],
            [31, 4, 4, 4, 4, 4, 4],
            [0; 7],
            [4, 12, 4, 4, 4, 4, 14],
            [14, 17, 1, 2, 4, 8, 31],
            [30, 1, 1, 14, 1, 1, 30],
        ];
        for (i, g) in glyphs.iter().enumerate() {
            for y in 0..7 * scale {
                for x in 0..5 * scale {
                    if g[y / scale] & (16 >> (x / scale)) != 0 {
                        data[((h - 7 * scale) / 2 + y) * w
                            + (w - 47 * scale) / 2
                            + i * 6 * scale
                            + x] = 0
                    }
                }
            }
        }
        let mut png = vec![];
        {
            let mut enc = png::Encoder::new(&mut png, w as u32, h as u32);
            enc.set_color(png::ColorType::Grayscale);
            enc.set_depth(png::BitDepth::Eight);
            enc.write_header().unwrap().write_image_data(&data).unwrap();
        }
        png
    }
    #[cfg(windows)]
    #[test]
    fn worker_idle() {
        if crate::paddle::discover().is_none() {
            return;
        }
        let w = OcrWorker::new(1);
        let out = w.recognize_png(&png()).unwrap();
        assert_eq!(out.engine_label, PADDLE);
        assert!(w.status().1);
        for _ in 0..50 {
            if !w.status().1 {
                break;
            }
            thread::sleep(Duration::from_millis(50));
        }
        assert!(!w.status().1);
        assert!(!w.recognize_png(&png()).unwrap().text.is_empty())
    }
}
