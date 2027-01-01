//! Independent native overlays and lazy WebView2 controllers.
pub mod surfaces;
pub mod webview;
pub use surfaces::NativeOverlay;
pub use webview::{Shell, TrayAction, UiCommand, UiEvent};
