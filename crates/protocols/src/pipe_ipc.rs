//! One compact UTF-8 JSON object per line, bounded even if the peer never sends LF.
use serde::{de::DeserializeOwned, Deserialize, Serialize};
use serde_json::Value;
use std::io::{self, BufRead, Read, Write};

pub const MAX_LINE_BYTES: usize = 1_048_576 + 1024;
#[derive(Clone, Deserialize, Serialize)]
#[serde(tag = "command", content = "payload", rename_all = "kebab-case")]
pub enum PipeCommand {
    Quick,
    Region,
    Settings,
    Quit,
    Status,
    ChromeSyncRelay(Value),
}
#[derive(Clone, Deserialize, Serialize)]
pub struct PipeResponse {
    pub ok: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub result: Option<Value>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub error: Option<String>,
}
pub fn read_line<T: DeserializeOwned>(r: &mut impl BufRead) -> io::Result<Option<T>> {
    let mut bytes = vec![];
    if r.take(MAX_LINE_BYTES as u64 + 1)
        .read_until(b'\n', &mut bytes)?
        == 0
    {
        return Ok(None);
    }
    if bytes.pop() != Some(b'\n') {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "unterminated or oversize IPC line",
        ));
    }
    Ok(Some(serde_json::from_slice(&bytes)?))
}
pub fn write_line(w: &mut impl Write, msg: &impl Serialize) -> io::Result<()> {
    let mut bytes = crate::bounded_json(msg, MAX_LINE_BYTES)?;
    bytes.push(b'\n');
    w.write_all(&bytes)?;
    w.flush()
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn bounded() {
        let mut b = vec![];
        write_line(&mut b, &PipeCommand::ChromeSyncRelay(Value::from("x\ny"))).unwrap();
        assert!(matches!(
            read_line::<PipeCommand>(&mut b.as_slice()),
            Ok(Some(PipeCommand::ChromeSyncRelay(_)))
        ));
        assert!(read_line::<Value>(&mut vec![b' '; MAX_LINE_BYTES + 1].as_slice()).is_err());
    }
}
