#[cfg(windows)]
mod glass;
#[cfg(windows)]
mod overlay;
#[cfg(windows)]
mod pill;
#[cfg(windows)]
mod region;
/// Encode an already cropped, tightly packed top-down RGB region.
pub fn encode_region_rgb(
    width: u32,
    height: u32,
    rgb: &[u8],
) -> Result<Vec<u8>, png::EncodingError> {
    let mut bytes = vec![];
    let mut encoder = png::Encoder::new(&mut bytes, width, height);
    encoder.set_color(png::ColorType::Rgb);
    encoder.set_compression(png::Compression::Fast);
    let mut writer = encoder.write_header()?;
    writer.write_image_data(rgb)?;
    writer.finish()?;
    Ok(bytes)
}
pub mod theme;
pub mod toolbar;
#[cfg(windows)]
pub use overlay::NativeOverlay;
#[cfg(not(windows))]
#[derive(Clone)]
pub struct NativeOverlay;
#[cfg(not(windows))]
impl NativeOverlay {
    pub fn start() -> std::io::Result<(
        Self,
        std::sync::mpsc::Receiver<margin_contract::NativeOverlayEvent>,
    )> {
        Err(std::io::ErrorKind::Unsupported.into())
    }
    pub fn send(&self, _: margin_contract::NativeOverlayCommand) -> std::io::Result<()> {
        Err(std::io::ErrorKind::Unsupported.into())
    }
    pub fn observe<T>(&self, _: &T) {}
}
