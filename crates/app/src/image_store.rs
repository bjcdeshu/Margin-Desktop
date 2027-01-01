//! Tokens are scoped to a single surface and never written to disk. Keep only the
//! original compressed PNG and a small preview; decoder buffers die on the worker.
use margin_contract::SurfaceId;
use std::{
    collections::{hash_map::RandomState, VecDeque},
    hash::BuildHasher,
    sync::Arc,
    time::{Duration, Instant},
};

pub const MAX_BYTES: usize = 24 * 1024 * 1024;
const TTL: Duration = Duration::from_secs(10 * 60);
const MAX_ITEMS: usize = 8;

pub fn token() -> String {
    let state = RandomState::new();
    format!("{:016x}{:016x}", state.hash_one(0u8), state.hash_one(1u8))
}

#[derive(Clone)]
pub struct Image {
    pub token: String,
    pub png: Arc<[u8]>,
    pub width: u32,
    pub height: u32,
    pub preview: String,
    owner: SurfaceId,
    created_at: Instant,
}
impl Image {
    pub fn decode(owner: SurfaceId, bytes: Vec<u8>) -> Option<Self> {
        if bytes.len() > MAX_BYTES {
            return None;
        }
        let mut decoder = png::Decoder::new(bytes.as_slice());
        decoder.set_transformations(png::Transformations::normalize_to_color8());
        let mut reader = decoder.read_info().ok()?;
        let (width, height) = reader.info().size();
        if width.max(height) > 32768 || width.checked_mul(height)? > 32 * 1024 * 1024 {
            return None;
        }
        let mut pixels = vec![0; reader.output_buffer_size()];
        let info = reader.next_frame(&mut pixels).ok()?;
        let step = width.max(height).div_ceil(320);
        let mut thumbnail = Vec::new();
        let mut encoder =
            png::Encoder::new(&mut thumbnail, width.div_ceil(step), height.div_ceil(step));
        encoder.set_color(info.color_type);
        encoder.set_compression(png::Compression::Fast);
        let channels = info.color_type.samples();
        let mut small = Vec::new();
        for row in pixels[..info.buffer_size()]
            .chunks_exact(info.line_size)
            .step_by(step as usize)
        {
            for pixel in row.chunks_exact(channels).step_by(step as usize) {
                small.extend_from_slice(pixel);
            }
        }
        let mut writer = encoder.write_header().ok()?;
        writer.write_image_data(&small).ok()?;
        writer.finish().ok()?;
        Some(Self {
            token: token(),
            png: bytes.into(),
            width,
            height,
            preview: margin_ui_win::webview::png_data_url(&thumbnail),
            owner,
            created_at: Instant::now(),
        })
    }
    fn size(&self) -> usize {
        self.png.len() + self.preview.len()
    }
}

#[derive(Default)]
pub struct ImageStore(VecDeque<Image>);
impl ImageStore {
    pub fn expire(&mut self) {
        self.0.retain(|i| i.created_at.elapsed() < TTL);
    }
    pub fn insert(&mut self, image: Image) -> bool {
        if image.size() > MAX_BYTES {
            return false;
        }
        self.expire();
        while self.0.len() >= MAX_ITEMS
            || self.0.iter().map(Image::size).sum::<usize>() + image.size() > MAX_BYTES
        {
            self.0.pop_front();
        }
        self.0.push_back(image);
        true
    }
    pub fn get(&self, owner: SurfaceId, token: &str) -> Option<&Image> {
        self.0
            .iter()
            .find(|i| i.owner == owner && i.token == token && i.created_at.elapsed() < TTL)
    }
    pub fn clear(&mut self, owner: SurfaceId) {
        self.0.retain(|i| i.owner != owner);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use SurfaceId::*;
    fn sample() -> Image {
        Image::decode(
            ResultCard,
            margin_ui_win::surfaces::encode_region_rgb(2, 1, &[3; 6]).unwrap(),
        )
        .unwrap()
    }
    #[test]
    fn evicts_oldest_and_scopes_tokens() {
        let mut store = ImageStore::default();
        let first = sample();
        assert_eq!((first.width, first.height), (2, 1));
        assert!(first.preview.starts_with("data:image/png;base64,"));
        let key = first.token.clone();
        assert!(store.insert(first));
        assert!(store.get(QuickTranslate, &key).is_none());
        for _ in 1..MAX_ITEMS {
            store.insert(sample());
        }
        assert!(store.get(ResultCard, &key).is_some());
        store.insert(sample());
        assert!(store.get(ResultCard, &key).is_none());
        store.clear(ResultCard);
        assert!(store.0.is_empty());
    }
    #[test]
    fn byte_limit_and_expiry() {
        let mut store = ImageStore::default();
        let mut big = sample();
        big.png = vec![0; MAX_BYTES / 2].into();
        assert!(store.insert(big.clone()));
        assert!(store.insert(big));
        assert_eq!(store.0.len(), 1);
        store.0[0].created_at -= TTL;
        store.expire();
        assert!(store.0.is_empty());
        assert!(Image::decode(ResultCard, vec![0; 30]).is_none());
    }
}
