//! PP-OCRv6 detector and recognizer preprocessing + DBNet/CTC postprocessing.
use crate::unavailable;
use margin_contract::MarginError;
use png::{ColorType, Decoder, Transformations};
#[derive(Copy, Clone, Debug)]
pub(super) struct Rect {
    l: usize,
    t: usize,
    r: usize,
    b: usize,
}
impl Rect {
    fn w(self) -> usize {
        self.r - self.l
    }
    fn h(self) -> usize {
        self.b - self.t
    }
}
pub(super) struct Image {
    w: usize,
    h: usize,
    rgb: Vec<[u8; 3]>,
}
impl Image {
    pub fn decode(png: &[u8]) -> Result<Self, MarginError> {
        let invalid = || unavailable("Invalid or oversized OCR image");
        let mut d = Decoder::new(png);
        d.set_transformations(Transformations::normalize_to_color8());
        let mut r = d.read_info().map_err(|_| invalid())?;
        let (w, h) = (r.info().width as usize, r.info().height as usize);
        if w < 2 || h < 2 || w.checked_mul(h).is_none_or(|n| n > 40_000_000) {
            return Err(invalid());
        }
        let mut data = vec![0; r.output_buffer_size()];
        let info = r.next_frame(&mut data).map_err(|_| invalid())?;
        if (info.width as usize, info.height as usize) != (w, h) {
            return Err(invalid());
        }
        let mut rgb = Vec::with_capacity(w * h);
        for p in data[..info.buffer_size()].chunks_exact(info.color_type.samples()) {
            let (c, a) = match info.color_type {
                ColorType::Rgb => ([p[0], p[1], p[2]], 255),
                ColorType::Rgba => ([p[0], p[1], p[2]], p[3]),
                ColorType::Grayscale => ([p[0]; 3], 255),
                ColorType::GrayscaleAlpha => ([p[0]; 3], p[1]),
                _ => return Err(invalid()),
            };
            rgb.push(c.map(|v| 255 - (((255 - v) as u16 * a as u16 + 127) / 255) as u8));
        }
        Ok(Self { w, h, rgb })
    }
    fn bounds(&self) -> Rect {
        Rect {
            l: 0,
            t: 0,
            r: self.w,
            b: self.h,
        }
    }
    // Bilinear sampling from the original, in pixel-center coordinates. Black
    // detector borders are -1.0; unused recognizer tensor columns stay 0.0.
    fn sample(&self, rect: Rect, x: f64, y: f64) -> [f32; 3] {
        let x = x.clamp(rect.l as f64, (rect.r - 1) as f64);
        let y = y.clamp(rect.t as f64, (rect.b - 1) as f64);
        let fx = x.fract() as f32;
        let fy = y.fract() as f32;
        let x = x as usize;
        let y = y as usize;
        let next = (x + 1).min(rect.r - 1);
        let below = (y + 1).min(rect.b - 1);
        std::array::from_fn(|i| {
            let row = |r: usize| {
                self.rgb[r * self.w + x][2 - i] as f32 * (1. - fx)
                    + self.rgb[r * self.w + next][2 - i] as f32 * fx
            };
            (row(y) * (1. - fy) + row(below) * fy) * (1. / 127.5) - 1.
        })
    }
    pub fn rec_tensor(&self, crop: Rect) -> (usize, Vec<f32>) {
        let rotate = crop.h() * 2 >= crop.w() * 3 && crop.h() > 36;
        let (w, h) = if rotate {
            (crop.h(), crop.w())
        } else {
            (crop.w(), crop.h())
        };
        let used = (48 * w).div_ceil(h).clamp(1, 3200);
        let width = 320.max(used);
        let mut data = vec![0.; 3 * 48 * width];
        for y in 0..48 {
            for x in 0..used {
                let u = (x as f64 + 0.5) * w as f64 / used as f64;
                let v = (y as f64 + 0.5) * h as f64 / 48.;
                let (u, v) = if rotate { (h as f64 - v, u) } else { (u, v) };
                for (i, c) in self
                    .sample(crop, crop.l as f64 + u - 0.5, crop.t as f64 + v - 0.5)
                    .into_iter()
                    .enumerate()
                {
                    data[(i * 48 + y) * width + x] = c;
                }
            }
        }
        (width, data)
    }
}

pub(super) struct Detector {
    work_w: usize,
    padded: usize,
    pad: usize,
    scale: f64,
    pub w: usize,
    pub h: usize,
}
impl Detector {
    pub fn new(img: &Image) -> Self {
        let scale = (30. / img.w.min(img.h) as f64)
            .max(1.)
            .min(2000. / img.w.max(img.h) as f64);
        let work_w = ((img.w as f64 * scale).round_ties_even() as usize).max(1);
        let work_h = ((img.h as f64 * scale).round_ties_even() as usize).max(1);
        let pad = if work_h <= 30 || work_w > 8 * work_h {
            (2 * (work_w / 8).max(30)).abs_diff(work_h) / 2
        } else {
            0
        };
        let padded = work_h + 2 * pad;
        let aligned = |n: usize| 32 * ((n as f64 / 32.).round_ties_even() as usize).max(1);
        Self {
            work_w,
            padded,
            pad,
            scale,
            w: aligned(work_w),
            h: aligned(padded),
        }
    }
    pub fn tensor(&self, img: &Image) -> Vec<f32> {
        let mut data = vec![-1.; 3 * self.w * self.h];
        let work_h = self.padded - 2 * self.pad;
        for y in 0..self.h {
            let v = (y as f64 + 0.5) * self.padded as f64 / self.h as f64 - self.pad as f64;
            if v < 0. || v >= work_h as f64 {
                continue;
            }
            let sy = v * img.h as f64 / work_h as f64 - 0.5;
            for x in 0..self.w {
                let sx = (x as f64 + 0.5) * img.w as f64 / self.w as f64 - 0.5;
                for (i, c) in img.sample(img.bounds(), sx, sy).into_iter().enumerate() {
                    data[(i * self.h + y) * self.w + x] = c;
                }
            }
        }
        data
    }
    pub fn boxes(&self, img: &Image, prob: &[f32]) -> Vec<Rect> {
        let (w, h) = (self.w, self.h);
        let mut boxes = Vec::new();
        if prob.len() < w * h {
            return boxes;
        }
        let mut mask = vec![false; w * h];
        // Threshold and 2x2 dilation followed by 8-connected components.
        for y in 0..h {
            for x in 0..w {
                let l = x.saturating_sub(1);
                let t = y.saturating_sub(1);
                mask[y * w + x] = [y * w + x, t * w + x, y * w + l, t * w + l]
                    .iter()
                    .any(|&i| prob[i] > 0.3);
            }
        }
        let mut queue = Vec::new();
        for start in 0..w * h {
            if !std::mem::take(&mut mask[start]) {
                continue;
            }
            queue.clear();
            queue.push(start);
            let (mut l, mut r, mut t, mut b) = (w, 0, h, 0);
            let mut total = 0.;
            let mut head = 0;
            while head < queue.len() {
                let pos = queue[head];
                head += 1;
                let x = pos % w;
                let y = pos / w;
                l = l.min(x);
                r = r.max(x + 1);
                t = t.min(y);
                b = b.max(y + 1);
                total += prob[pos] as f64;
                for j in y.saturating_sub(1)..=(y + 1).min(h - 1) {
                    for i in x.saturating_sub(1)..=(x + 1).min(w - 1) {
                        if std::mem::take(&mut mask[j * w + i]) {
                            queue.push(j * w + i);
                        }
                    }
                }
            }
            let (bw, bh) = (r - l, b - t);
            if bw < 3 || bh < 3 || head < 6 || total / (head as f64) < 0.45 {
                continue;
            }
            let grow = (bw * bh) as f64 * 1.65 / (2 * (bw + bh)) as f64;
            let x = |n: f64| n * (self.work_w as f64 / w as f64) / self.scale;
            let y = |n: f64| (n * (self.padded as f64 / h as f64) - self.pad as f64) / self.scale;
            let l = (x(l as f64 - grow).floor() - 2.).clamp(0., (img.w - 1) as f64) as usize;
            let r = (x(r as f64 + grow).ceil() + 2.).clamp((l + 1) as f64, img.w as f64) as usize;
            let t = (y(t as f64 - grow).floor() - 1.).clamp(0., (img.h - 1) as f64) as usize;
            let b = (y(b as f64 + grow).ceil() + 1.).clamp((t + 1) as f64, img.h as f64) as usize;
            if r - l >= 4 && b - t >= 4 {
                boxes.push(Rect { l, t, r, b })
            }
        }
        boxes.sort_by_key(|r| (r.t, r.l));
        if boxes.is_empty() && img.h <= 96 && img.w >= 12 {
            boxes.push(img.bounds())
        }
        boxes
    }
}

pub(super) fn ctc(logits: &[f32], dims: &[i64], vocab: &[String]) -> Option<String> {
    let &[1, steps, classes] = dims else {
        return None;
    };
    if classes <= 1 || steps <= 0 || steps.checked_mul(classes)? != logits.len() as i64 {
        return None;
    }
    let mut text = String::new();
    let mut score = 0.;
    let mut count = 0;
    let mut prev = 0;
    for step in logits.chunks_exact(classes as usize) {
        let mut best = 0;
        for i in 1..step.len() {
            if step[i] > step[best] {
                best = i
            }
        }
        if best != 0 && best != prev && best < vocab.len() {
            text.push_str(&vocab[best]);
            score += step[best] as f64;
            count += 1
        }
        prev = best;
    }
    (count != 0 && score / count as f64 >= 0.5 && !text.trim().is_empty())
        .then(|| text.trim().into())
}
fn cjk(c: char) -> bool {
    matches!(c as u32,0x2e80..=0x9fff|0xf900..=0xfaff|0xff00..=0xffef|0x10000..)
}
pub(super) fn assemble(pieces: Vec<(Rect, String)>) -> String {
    let mut groups: Vec<(Rect, Vec<(Rect, String)>)> = Vec::new();
    for (p, s) in pieces {
        if let Some((b, row)) = groups
            .iter_mut()
            .find(|(b, _)| b.b.min(p.b).saturating_sub(b.t.max(p.t)) * 2 >= b.h().min(p.h()))
        {
            row.push((p, s));
            b.l = b.l.min(p.l);
            b.r = b.r.max(p.r);
            b.t = b.t.min(p.t);
            b.b = b.b.max(p.b)
        } else {
            groups.push((p, vec![(p, s)]))
        }
    }
    groups.sort_by_key(|(r, _)| r.t);
    let mut lines = vec![];
    for (_, mut row) in groups {
        row.sort_by_key(|(r, _)| r.l);
        let mut line = String::new();
        let mut last: Option<Rect> = None;
        for (rect, s) in row {
            if let Some(prev) = last {
                if rect.l.saturating_sub(prev.r) >= rect.h().min(prev.h())
                    || !line.ends_with(cjk)
                    || !s.starts_with(cjk)
                {
                    line.push(' ')
                }
            }
            line.push_str(&s);
            last = Some(rect)
        }
        lines.push(line)
    }
    lines.join("\n")
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn decode_and_pad() {
        let vocab = ["".into(), "文".into()];
        assert_eq!(
            ctc(&[0., 1., 0., 1., 1., 0., 0., 1.], &[1, 4, 2], &vocab).unwrap(),
            "文文"
        );
        let img = Image {
            w: 400,
            h: 20,
            rgb: vec![[255; 3]; 8000],
        };
        let d = Detector::new(&img);
        assert!(d.pad > 0);
        let t = d.tensor(&img);
        assert_eq!(t[0], -1.);
        assert_eq!(t[d.w * d.h / 2], 1.);
    }
}
