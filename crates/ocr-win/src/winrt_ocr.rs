//! Windows.Media.Ocr fallback. Calls run in a balanced WinRT MTA apartment.
use crate::unavailable;
use margin_contract::MarginError;
fn cjk(c: char) -> bool {
    matches!(c as u32,0x3040..=0x30ff|0x3400..=0x4dbf|0x4e00..=0x9fff)
}
fn wide(c: char) -> bool {
    cjk(c) || matches!(c as u32,0x3000..=0x303f|0xff00..=0xffef)
}
pub fn normalize_words(words: impl IntoIterator<Item = impl AsRef<str>>) -> String {
    let mut out = String::new();
    for word in words {
        let w = word.as_ref();
        let Some(c) = w.chars().next() else { continue };
        if let Some(prev) = out.chars().next_back() {
            if !wide(prev) && !wide(c)
                || prev.is_ascii_alphanumeric() && cjk(c)
                || cjk(prev) && c.is_ascii_alphanumeric()
            {
                out.push(' ')
            }
        }
        out.push_str(w)
    }
    out.trim().to_owned()
}
pub fn recognize_png(png: &[u8]) -> Result<String, MarginError> {
    #[cfg(not(windows))]
    {
        let _ = png;
        Err(unavailable("Windows OCR requires Windows"))
    }
    #[cfg(windows)]
    {
        native::recognize(png)
            .map_err(|_| unavailable("Windows OCR unavailable or no language pack installed"))
    }
}
#[cfg(windows)]
mod native {
    use windows::{
        core::Result,
        Graphics::Imaging::{BitmapAlphaMode, BitmapDecoder, BitmapPixelFormat},
        Media::Ocr::{OcrEngine, OcrResult},
        Storage::Streams::{DataWriter, InMemoryRandomAccessStream},
        Win32::System::WinRT::{RoInitialize, RoUninitialize, RO_INIT_MULTITHREADED},
    };
    struct Apartment;
    impl Apartment {
        fn enter() -> Result<Self> {
            // SAFETY: this is a fresh worker thread. Balance even a successful S_FALSE.
            unsafe { RoInitialize(RO_INIT_MULTITHREADED)? };
            Ok(Self)
        }
    }
    impl Drop for Apartment {
        fn drop(&mut self) {
            unsafe { RoUninitialize() }
        }
    }
    fn engines() -> Vec<OcrEngine> {
        let mut engines = vec![];
        if let Ok(langs) = OcrEngine::AvailableRecognizerLanguages() {
            for prefix in ["en", "zh", "ja"] {
                for lang in &langs {
                    if lang
                        .LanguageTag()
                        .is_ok_and(|t| t.to_string().to_ascii_lowercase().starts_with(prefix))
                    {
                        if let Ok(e) = OcrEngine::TryCreateFromLanguage(&lang) {
                            engines.push(e);
                            break;
                        }
                    }
                }
            }
        }
        if engines.is_empty() {
            if let Ok(e) = OcrEngine::TryCreateFromUserProfileLanguages() {
                engines.push(e)
            } else if let Ok(l) = OcrEngine::AvailableRecognizerLanguages().and_then(|v| v.GetAt(0))
            {
                if let Ok(e) = OcrEngine::TryCreateFromLanguage(&l) {
                    engines.push(e)
                }
            }
        }
        engines
    }
    fn format(result: &OcrResult) -> Result<String> {
        let mut lines = vec![];
        for line in result.Lines()? {
            let words: Vec<_> = line
                .Words()?
                .into_iter()
                .map(|w| w.Text().map(|s| s.to_string()))
                .collect::<Result<_>>()?;
            let text = if words.is_empty() {
                line.Text()?.to_string()
            } else {
                super::normalize_words(words)
            };
            if !text.trim().is_empty() {
                lines.push(text)
            }
        }
        Ok(lines.join("\n").trim().to_owned())
    }
    pub fn recognize(png: &[u8]) -> Result<String> {
        let _apartment = Apartment::enter()?;
        let stream = InMemoryRandomAccessStream::new()?;
        let writer = DataWriter::CreateDataWriter(&stream)?;
        writer.WriteBytes(png)?;
        writer.StoreAsync()?.get()?;
        writer.FlushAsync()?.get()?;
        writer.DetachStream()?;
        stream.Seek(0)?;
        let decoder = BitmapDecoder::CreateAsync(&stream)?.get()?;
        let max = OcrEngine::MaxImageDimension()?;
        if decoder.PixelWidth()? > max || decoder.PixelHeight()? > max {
            return Err(windows::core::Error::from_hresult(
                windows::Win32::Foundation::E_INVALIDARG,
            ));
        }
        let bitmap = decoder
            .GetSoftwareBitmapConvertedAsync(
                BitmapPixelFormat::Bgra8,
                BitmapAlphaMode::Premultiplied,
            )?
            .get()?;
        let mut empty = false;
        for engine in engines() {
            let Ok(result) = engine.RecognizeAsync(&bitmap).and_then(|op| op.get()) else {
                continue;
            };
            let text = format(&result)?;
            if !text.is_empty() {
                return Ok(text);
            }
            empty = true;
        }
        if empty {
            Ok(String::new())
        } else {
            Err(windows::core::Error::from_hresult(
                windows::Win32::Foundation::E_FAIL,
            ))
        }
    }
    #[test]
    fn real_winrt() {
        let _a = Apartment::enter().unwrap();
        if !engines().is_empty() {
            let result = recognize(&crate::service::tests::png()).unwrap();
            eprintln!("WinRT OCR: {result}");
            assert!(!result.is_empty());
        }
    }
}
#[cfg(test)]
mod tests {
    #[test]
    fn mixed() {
        assert_eq!(
            super::normalize_words(["你", "好", "Rust", "123", "。"]),
            "你好 Rust 123。"
        );
    }
}
