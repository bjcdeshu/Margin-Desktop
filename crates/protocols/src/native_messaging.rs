//! Chrome native messaging. Treat EOF between frames differently from truncation.
use margin_contract::PINNED_WEB_EXTENSION_ID;
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::io::{self, Read, Write};

pub const MAX_MESSAGE_BYTES: usize = 1_048_576;

/// Accept argv with or without the executable name. No other origin or switches.
pub fn is_chrome_native_host_args(args: &[String]) -> bool {
    let mut args = args;
    if args
        .first()
        .is_some_and(|s| !s.starts_with('-') && !s.contains("://") && !s.is_empty())
    {
        args = &args[1..];
    }
    let Some((origin, tail)) = args.split_first() else {
        return false;
    };
    origin == &format!("chrome-extension://{PINNED_WEB_EXTENSION_ID}/")
        && match tail {
            [] => true,
            [arg] => arg
                .strip_prefix("--parent-window=")
                .is_some_and(|n| n.bytes().all(|c| c.is_ascii_digit()) && n.parse::<u64>().is_ok()),
            _ => false,
        }
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(tag = "type", rename_all = "camelCase")]
pub enum NativeHostRequest {
    #[serde(alias = "Ping")]
    Ping,
    #[serde(alias = "preview-sync", alias = "PreviewSync")]
    PreviewSync {
        #[serde(alias = "config")]
        payload: Value,
    },
    #[serde(alias = "apply-sync", alias = "ApplySync")]
    ApplySync {
        #[serde(alias = "config")]
        payload: Value,
    },
}
#[derive(Clone, Serialize, Deserialize)]
pub struct NativeHostResponse {
    pub ok: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub result: Option<Value>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub error: Option<String>,
}

pub fn read_frame(r: &mut impl Read) -> io::Result<Option<Value>> {
    let mut hdr = [0; 4];
    loop {
        match r.read(&mut hdr[..1]) {
            Ok(0) => return Ok(None),
            Ok(_) => break,
            Err(e) if e.kind() == io::ErrorKind::Interrupted => continue,
            Err(e) => return Err(e),
        }
    }
    r.read_exact(&mut hdr[1..])?;
    let n = u32::from_le_bytes(hdr) as usize;
    if !(1..=MAX_MESSAGE_BYTES).contains(&n) {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "invalid native message length",
        ));
    }
    let mut bytes = vec![0; n];
    r.read_exact(&mut bytes)?;
    Ok(Some(serde_json::from_slice(&bytes)?))
}
pub fn write_frame(w: &mut impl Write, msg: &impl Serialize) -> io::Result<()> {
    let data = crate::bounded_json(msg, MAX_MESSAGE_BYTES)?;
    w.write_all(&(data.len() as u32).to_le_bytes())?;
    w.write_all(&data)?;
    w.flush()
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn frames() {
        let mut buf = vec![];
        let value = serde_json::json!({"text":"世界"});
        write_frame(&mut buf, &value).unwrap();
        assert_eq!(&buf[..4], &[17, 0, 0, 0]);
        let mut s = &buf[..];
        assert_eq!(read_frame(&mut s).unwrap(), Some(value));
        assert_eq!(read_frame(&mut s).unwrap(), None);
        for b in [
            &buf[..3],
            &buf[..6],
            &[1, 0, 16, 0],
            &[0, 0, 0, 0],
            &[1, 0, 0, 0, 255],
        ] {
            assert!(read_frame(&mut &b[..]).is_err());
        }
        assert!(write_frame(&mut vec![], &"x".repeat(MAX_MESSAGE_BYTES)).is_err());
    }
    #[test]
    fn typed_requests_and_exact_limit() {
        for value in [
            serde_json::json!({"type":"ping"}),
            serde_json::json!({"type":"previewSync","payload":{}}),
            serde_json::json!({"type":"applySync","payload":{}}),
        ] {
            let request: NativeHostRequest = serde_json::from_value(value.clone()).unwrap();
            assert_eq!(serde_json::to_value(request).unwrap(), value);
        }
        let msg = "a".repeat(MAX_MESSAGE_BYTES - 2);
        let mut buf = vec![];
        write_frame(&mut buf, &msg).unwrap();
        assert_eq!(
            read_frame(&mut buf.as_slice()).unwrap(),
            Some(Value::from(msg))
        );
        buf.clear();
        assert!(write_frame(&mut buf, &"a".repeat(MAX_MESSAGE_BYTES)).is_err());
        assert!(buf.is_empty());
    }
    #[test]
    fn origin() {
        let mut args = vec![
            format!("chrome-extension://{PINNED_WEB_EXTENSION_ID}/"),
            "--parent-window=0".into(),
        ];
        assert!(is_chrome_native_host_args(&args));
        args[0].push('x');
        assert!(!is_chrome_native_host_args(&args));
    }
}
