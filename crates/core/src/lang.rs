/// Margin Web counts Unicode scalars, excluding whitespace (not bytes or UTF-16 units).
pub fn resolve_bidirectional_target(
    text: &str,
    input_target: &str,
    fallback_target: &str,
) -> String {
    let primary = if input_target.trim().is_empty() {
        "en"
    } else {
        input_target.trim()
    };
    let fallback = if fallback_target.trim().is_empty() {
        "zh-CN"
    } else {
        fallback_target.trim()
    };
    let (mut kana, mut hangul, mut latin, mut cyrillic, mut arabic) =
        (false, false, false, false, false);
    let (mut total, mut cjk) = (0u64, 0u64);
    for c in text.chars().filter(|c| !c.is_whitespace()) {
        total += 1;
        match c as u32 {
            0x3040..=0x30ff => {
                kana = true;
                cjk += 1;
            }
            0xac00..=0xd7af => {
                hangul = true;
                cjk += 1;
            }
            0x3400..=0x4dbf | 0x4e00..=0x9fff | 0xf900..=0xfaff => cjk += 1,
            0x400..=0x4ff => cyrillic = true,
            0x600..=0x6ff => arabic = true,
            _ => latin |= c.is_ascii_alphabetic(),
        }
    }
    let lang = primary
        .split('-')
        .next()
        .unwrap_or_default()
        .to_ascii_lowercase();
    let same = if total > 0 && cjk * 100 >= total * 15 {
        match lang.as_str() {
            "zh" => !kana && !hangul,
            "ja" => kana,
            "ko" => hangul,
            _ => false,
        }
    } else {
        match lang.as_str() {
            "en" => latin,
            "ru" => cyrillic,
            "ar" => arabic,
            _ => false,
        }
    };
    if same { fallback } else { primary }.to_owned()
}
