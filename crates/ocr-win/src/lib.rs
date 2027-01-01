//! Single-owner WinShun PP-OCRv6 + Windows.Media.Ocr fallback.
pub mod paddle;
pub mod service;
pub mod winrt_ocr;
use margin_contract::{ErrorCode, MarginError};
pub use service::{OcrOutput, OcrWorker};
fn unavailable(why: &str) -> MarginError {
    MarginError::new(ErrorCode::OcrUnavailable, why)
}
