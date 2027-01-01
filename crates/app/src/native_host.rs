//! GUI-subsystem binaries cannot rely on Rust's console stdio wrappers. Duplicate the
//! inherited handles, never close the originals, and use only the selected framing.
use margin_protocols::native_messaging::{read_frame, write_frame};
use margin_win32::ipc::{self, Request};
use serde_json::{json, Value};
use std::{
    fs::File,
    io::{self, BufReader, Write},
    os::windows::io::BorrowedHandle,
    path::Path,
};
use windows_sys::Win32::{
    Foundation::INVALID_HANDLE_VALUE,
    Storage::FileSystem::{GetFileType, FILE_TYPE_DISK, FILE_TYPE_PIPE},
    System::Console::*,
};

fn standard(id: STD_HANDLE) -> io::Result<File> {
    // SAFETY: the OS owns these handles for the process lifetime; only the duplicate escapes.
    unsafe {
        let handle = GetStdHandle(id);
        if handle.is_null() || handle == INVALID_HANDLE_VALUE {
            return Err(io::ErrorKind::NotConnected.into());
        }
        Ok(File::from(
            BorrowedHandle::borrow_raw(handle).try_clone_to_owned()?,
        ))
    }
}

pub fn redirected() -> bool {
    // SAFETY: GetFileType also accepts invalid handles, returning FILE_TYPE_UNKNOWN.
    matches!(
        unsafe { GetFileType(GetStdHandle(STD_INPUT_HANDLE)) },
        FILE_TYPE_PIPE | FILE_TYPE_DISK
    )
}

pub fn streams() -> io::Result<(BufReader<File>, File)> {
    Ok((
        BufReader::new(standard(STD_INPUT_HANDLE)?),
        standard(STD_OUTPUT_HANDLE)?,
    ))
}

pub fn print_status(value: &Value) {
    // Only --status may attach to a parent console. Respect existing redirection.
    let mut output = standard(STD_OUTPUT_HANDLE);
    if output.is_err() && unsafe { AttachConsole(ATTACH_PARENT_PROCESS) } != 0 {
        output = standard(STD_OUTPUT_HANDLE);
    }
    if let Ok(mut out) = output {
        let _ = writeln!(out, "{value}");
    }
}

pub fn relay(dir: &Path) -> io::Result<()> {
    let (mut input, mut output) = streams()?;
    while let Some(message) = read_frame(&mut input)? {
        let reply = ipc::request(dir, &Request::ChromeSyncRelay(message)).unwrap_or_else(
            |_| json!({"ok":false,"error":"未连接 Margin Desktop，请先启动桌面端。"}),
        );
        write_frame(&mut output, &reply)?;
    }
    Ok(())
}
