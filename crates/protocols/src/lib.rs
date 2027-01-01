#![forbid(unsafe_code)]
//! Portable IPC and deterministic interaction policies. No hooks or OS handles.
pub mod interaction;
pub mod native_messaging;
pub mod pipe_ipc;
pub mod winshun;

/// Refuse an oversize message during serialization, before writing even a
/// partial length prefix to the transport or buffering the entire document.
fn bounded_json(value: &impl serde::Serialize, limit: usize) -> std::io::Result<Vec<u8>> {
    use std::io;
    struct Buffer {
        bytes: Vec<u8>,
        limit: usize,
    }
    impl io::Write for Buffer {
        fn write(&mut self, data: &[u8]) -> io::Result<usize> {
            if data.len() > self.limit - self.bytes.len() {
                return Err(io::Error::new(
                    io::ErrorKind::InvalidInput,
                    "oversize JSON message",
                ));
            }
            self.bytes.extend_from_slice(data);
            Ok(data.len())
        }
        fn flush(&mut self) -> io::Result<()> {
            Ok(())
        }
    }
    let mut buffer = Buffer {
        bytes: vec![],
        limit,
    };
    serde_json::to_writer(&mut buffer, value)?;
    Ok(buffer.bytes)
}
