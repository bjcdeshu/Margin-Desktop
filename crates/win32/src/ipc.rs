//! Local single-instance coordination. Pipe ACLs use the actual token user SID.
use margin_protocols::native_messaging;
pub use margin_protocols::pipe_ipc::PipeCommand as Request;
use serde_json::Value;
use std::{io, path::Path};

pub fn cli_command(arg: &str) -> Option<Request> {
    Some(match arg {
        "--quick" => Request::Quick,
        "--settings" => Request::Settings,
        "--region" => Request::Region,
        "--quit" => Request::Quit,
        "--status" => Request::Status,
        _ => return None,
    })
}
pub fn instance_key(dir: &Path) -> String {
    let p = dir
        .canonicalize()
        .or_else(|_| std::path::absolute(dir))
        .unwrap_or_else(|_| dir.to_owned());
    let path = p.to_string_lossy().replace('/', "\\").to_lowercase();
    let hash = path
        .trim_start_matches(r"\\?\")
        .trim_end_matches('\\')
        .bytes()
        .fold(0xcbf29ce484222325u64, |h, b| {
            (h ^ b as u64).wrapping_mul(1099511628211)
        });
    format!("MarginDesktop_v2_{hash:016x}")
}
pub fn relay_chrome(dir: &Path, args: &[String]) -> io::Result<()> {
    if !native_messaging::is_chrome_native_host_args(args) {
        return Err(io::ErrorKind::PermissionDenied.into());
    }
    let (mut input, mut output) = (io::stdin().lock(), io::stdout().lock());
    while let Some(value) = native_messaging::read_frame(&mut input)? {
        let result = request(dir, &Request::ChromeSyncRelay(value))
            .unwrap_or_else(|_| serde_json::json!({"ok":false,"error":"Desktop unavailable"}));
        native_messaging::write_frame(&mut output, &result)?;
    }
    Ok(())
}
#[cfg(not(windows))]
mod platform {
    use super::*;
    pub struct InstanceGuard;
    pub struct PipeServer;
    pub fn acquire_instance(_: &Path, _: bool) -> io::Result<Option<InstanceGuard>> {
        crate::unsupported()
    }
    pub fn serve(
        _: &Path,
        _: impl Fn(Request) -> Value + Send + 'static,
    ) -> io::Result<PipeServer> {
        crate::unsupported()
    }
    pub fn request(_: &Path, _: &Request) -> io::Result<Value> {
        crate::unsupported()
    }
    pub fn set_autostart(_: &Path, _: bool, _: bool) -> io::Result<()> {
        crate::unsupported()
    }
    pub fn register_chrome_host(_: &Path, _: &Path) -> io::Result<()> {
        crate::unsupported()
    }
}
#[cfg(windows)]
mod platform {
    use super::*;
    use crate::wide;
    use margin_protocols::pipe_ipc;
    use std::{
        os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle},
        ptr::{null, null_mut},
        sync::Arc,
        thread,
        time::{Duration, Instant},
    };
    use windows_sys::Win32::{
        Foundation::*,
        Security::{Authorization::*, *},
        Storage::FileSystem::*,
        System::{Pipes::*, Registry::*, Threading::*, IO::*},
    };
    fn owned(h: HANDLE) -> io::Result<OwnedHandle> {
        if h.is_null() || h == INVALID_HANDLE_VALUE {
            return Err(io::Error::last_os_error());
        }
        Ok(unsafe { OwnedHandle::from_raw_handle(h) })
    }
    fn ensure(ok: i32) -> io::Result<()> {
        if ok == 0 {
            Err(io::Error::last_os_error())
        } else {
            Ok(())
        }
    }
    fn user_sid(process: HANDLE) -> io::Result<String> {
        unsafe {
            let mut h = null_mut();
            ensure(OpenProcessToken(process, TOKEN_QUERY, &mut h))?;
            let token = owned(h)?;
            let mut buf = [0usize; 128];
            ensure(GetTokenInformation(
                token.as_raw_handle(),
                TokenUser,
                buf.as_mut_ptr().cast(),
                size_of_val(&buf) as _,
                &mut 0,
            ))?;
            let mut sid = null_mut();
            ensure(ConvertSidToStringSidW(
                (*buf.as_ptr().cast::<TOKEN_USER>()).User.Sid,
                &mut sid,
            ))?;
            let mut n = 0;
            while *sid.add(n) != 0 {
                n += 1
            }
            let text = String::from_utf16_lossy(std::slice::from_raw_parts(sid, n));
            LocalFree(sid.cast());
            Ok(text)
        }
    }
    fn with_acl(
        create: impl FnOnce(*const SECURITY_ATTRIBUTES) -> HANDLE,
    ) -> io::Result<OwnedHandle> {
        unsafe {
            let sid = user_sid(GetCurrentProcess())?;
            let mut sd = null_mut();
            ensure(ConvertStringSecurityDescriptorToSecurityDescriptorW(
                wide(&format!("D:P(A;;GA;;;{sid})")).as_ptr(),
                SDDL_REVISION_1,
                &mut sd,
                null_mut(),
            ))?;
            let handle = owned(create(&SECURITY_ATTRIBUTES {
                nLength: size_of::<SECURITY_ATTRIBUTES>() as _,
                lpSecurityDescriptor: sd,
                bInheritHandle: 0,
            }));
            LocalFree(sd);
            handle
        }
    }
    /// Win32 mutexes belong to the acquiring thread.
    pub struct InstanceGuard(OwnedHandle, std::marker::PhantomData<*mut ()>);
    impl Drop for InstanceGuard {
        fn drop(&mut self) {
            unsafe {
                ReleaseMutex(self.0.as_raw_handle());
            }
        }
    }
    pub fn acquire_instance(dir: &Path, winshun: bool) -> io::Result<Option<InstanceGuard>> {
        let name = wide(&format!(r"Local\{}", instance_key(dir)));
        let h = with_acl(|a| unsafe { CreateMutexW(a, 0, name.as_ptr()) })?;
        let wait = |ms| unsafe { WaitForSingleObject(h.as_raw_handle(), ms) };
        let mut result = wait(0);
        if result == WAIT_TIMEOUT {
            if !winshun {
                return Ok(None);
            }
            let deadline = Instant::now() + Duration::from_secs(3);
            let _ = exchange(
                dir,
                &Request::Quit,
                Instant::now() + Duration::from_millis(750),
            );
            result = wait(
                deadline
                    .saturating_duration_since(Instant::now())
                    .as_millis() as _,
            );
        }
        match result {
            WAIT_OBJECT_0 | WAIT_ABANDONED => Ok(Some(InstanceGuard(h, std::marker::PhantomData))),
            WAIT_TIMEOUT => Err(io::ErrorKind::TimedOut.into()),
            _ => Err(io::Error::last_os_error()),
        }
    }
    fn pipe_name(dir: &Path) -> Vec<u16> {
        wide(&format!(r"\\.\pipe\{}", instance_key(dir)))
    }
    fn event() -> io::Result<OwnedHandle> {
        unsafe { owned(CreateEventW(null(), 1, 0, null())) }
    }
    struct Pipe {
        file: OwnedHandle,
        stop: Arc<OwnedHandle>,
    }
    impl Pipe {
        fn raw(&self) -> HANDLE {
            self.file.as_raw_handle()
        }
        /// Drain cancelled I/O before dropping OVERLAPPED or its borrowed buffer.
        fn perform(
            &self,
            deadline: Option<Instant>,
            start: impl FnOnce(*mut OVERLAPPED) -> i32,
        ) -> io::Result<usize> {
            unsafe {
                let done = event()?;
                let mut ov: OVERLAPPED = std::mem::zeroed();
                ov.hEvent = done.as_raw_handle();
                if start(&mut ov) == 0 {
                    let err = GetLastError();
                    if err != ERROR_IO_PENDING {
                        return Err(io::Error::from_raw_os_error(err as _));
                    }
                    let ms = deadline.map_or(INFINITE, |d| {
                        d.saturating_duration_since(Instant::now()).as_millis() as u32
                    });
                    let handles = [self.stop.as_raw_handle(), ov.hEvent];
                    if WaitForMultipleObjects(2, handles.as_ptr(), 0, ms) != WAIT_OBJECT_0 + 1 {
                        CancelIoEx(self.raw(), &ov);
                        GetOverlappedResult(self.raw(), &ov, &mut 0, 1);
                        return Err(io::ErrorKind::TimedOut.into());
                    }
                }
                let mut n = 0;
                ensure(GetOverlappedResult(self.raw(), &ov, &mut n, 0))?;
                Ok(n as _)
            }
        }
        fn read<T: serde::de::DeserializeOwned>(&self, deadline: Instant) -> io::Result<T> {
            let mut bytes = Vec::new();
            let mut buf = [0u8; 8192];
            while bytes.len() <= pipe_ipc::MAX_LINE_BYTES {
                let n = self.perform(Some(deadline), |ov| unsafe {
                    ReadFile(self.raw(), buf.as_mut_ptr(), buf.len() as _, null_mut(), ov)
                })?;
                if n == 0 {
                    break;
                }
                bytes.extend_from_slice(&buf[..n]);
                if buf[..n].contains(&b'\n') {
                    return pipe_ipc::read_line(&mut bytes.as_slice())?
                        .ok_or(io::ErrorKind::UnexpectedEof.into());
                }
            }
            Err(io::ErrorKind::InvalidData.into())
        }
        fn write(&self, v: &impl serde::Serialize, deadline: Instant) -> io::Result<()> {
            let mut data = vec![];
            pipe_ipc::write_line(&mut data, v)?;
            let n = self.perform(Some(deadline), |ov| unsafe {
                WriteFile(self.raw(), data.as_ptr(), data.len() as _, null_mut(), ov)
            })?;
            if n != data.len() {
                return Err(io::ErrorKind::WriteZero.into());
            }
            Ok(())
        }
    }
    pub struct PipeServer {
        stop: Arc<OwnedHandle>,
        join: Option<thread::JoinHandle<()>>,
    }
    impl Drop for PipeServer {
        fn drop(&mut self) {
            unsafe {
                SetEvent(self.stop.as_raw_handle());
            }
            if let Some(j) = self.join.take() {
                let _ = j.join();
            }
        }
    }
    pub fn serve(
        dir: &Path,
        handler: impl Fn(Request) -> Value + Send + 'static,
    ) -> io::Result<PipeServer> {
        let name = pipe_name(dir);
        let file = with_acl(|a| unsafe {
            CreateNamedPipeW(
                name.as_ptr(),
                PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE | FILE_FLAG_OVERLAPPED,
                PIPE_TYPE_BYTE | PIPE_REJECT_REMOTE_CLIENTS,
                1,
                65536,
                65536,
                500,
                a,
            )
        })?;
        let stop = Arc::new(event()?);
        let pipe = Pipe {
            file,
            stop: stop.clone(),
        };
        let join = thread::Builder::new()
            .name("margin-pipe".into())
            .spawn(move || unsafe {
                while WaitForSingleObject(pipe.stop.as_raw_handle(), 0) == WAIT_TIMEOUT {
                    if let Err(e) = pipe.perform(None, |ov| ConnectNamedPipe(pipe.raw(), ov)) {
                        // A client may connect and close before ConnectNamedPipe runs.
                        if e.raw_os_error() == Some(ERROR_NO_DATA as i32) {
                            DisconnectNamedPipe(pipe.raw());
                            continue;
                        }
                        if e.raw_os_error() != Some(ERROR_PIPE_CONNECTED as i32) {
                            break;
                        }
                    }
                    if let Ok(req) = pipe.read(Instant::now() + Duration::from_secs(3)) {
                        let response = handler(req);
                        let end = Instant::now() + Duration::from_secs(3);
                        if pipe.write(&response, end).is_ok() {
                            // Wait for client close (or ACK). DisconnectNamedPipe discards unread bytes.
                            let mut ack = 0u8;
                            let _ = pipe.perform(Some(end), |ov| {
                                ReadFile(pipe.raw(), &mut ack, 1, null_mut(), ov)
                            });
                        }
                    }
                    DisconnectNamedPipe(pipe.raw());
                }
            })?;
        Ok(PipeServer {
            stop,
            join: Some(join),
        })
    }
    pub fn request(dir: &Path, req: &Request) -> io::Result<Value> {
        exchange(dir, req, Instant::now() + Duration::from_secs(5))
    }
    fn exchange(dir: &Path, req: &Request, end: Instant) -> io::Result<Value> {
        let path = pipe_name(dir);
        unsafe {
            let file = loop {
                match owned(CreateFileW(
                    path.as_ptr(),
                    GENERIC_READ | GENERIC_WRITE,
                    0,
                    null(),
                    OPEN_EXISTING,
                    FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION,
                    null_mut(),
                )) {
                    Ok(f) => break f,
                    Err(e)
                        if e.raw_os_error() == Some(ERROR_PIPE_BUSY as i32)
                            && Instant::now() < end =>
                    {
                        WaitNamedPipeW(path.as_ptr(), 25);
                    }
                    Err(e) => return Err(e),
                }
            };
            let pipe = Pipe {
                file,
                stop: Arc::new(event()?),
            };
            let mut pid = 0;
            ensure(GetNamedPipeServerProcessId(pipe.raw(), &mut pid))?;
            let process = owned(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid))?;
            if user_sid(process.as_raw_handle())? != user_sid(GetCurrentProcess())? {
                return Err(io::ErrorKind::PermissionDenied.into());
            }
            pipe.write(req, end)?;
            pipe.read(end)
        }
    }
    fn registry(key: &str, name: &str, value: Option<&str>) -> io::Result<()> {
        unsafe {
            let mut h = null_mut();
            let n = wide(name);
            let status = RegCreateKeyExW(
                HKEY_CURRENT_USER,
                wide(key).as_ptr(),
                0,
                null(),
                0,
                KEY_SET_VALUE,
                null(),
                &mut h,
                null_mut(),
            );
            if status != 0 {
                return Err(io::Error::from_raw_os_error(status as _));
            }
            let result = if let Some(v) = value {
                let data = wide(v);
                RegSetValueExW(
                    h,
                    n.as_ptr(),
                    0,
                    REG_SZ,
                    data.as_ptr().cast(),
                    (data.len() * 2) as _,
                )
            } else {
                RegDeleteValueW(h, n.as_ptr())
            };
            RegCloseKey(h);
            if result == 0 || (value.is_none() && result == ERROR_FILE_NOT_FOUND) {
                Ok(())
            } else {
                Err(io::Error::from_raw_os_error(result as _))
            }
        }
    }
    pub fn set_autostart(exe: &Path, enabled: bool, winshun: bool) -> io::Result<()> {
        if winshun {
            return Ok(());
        }
        let command = format!("\"{}\"", std::path::absolute(exe)?.display());
        registry(
            r"Software\Microsoft\Windows\CurrentVersion\Run",
            "MarginDesktop",
            enabled.then_some(command.as_str()),
        )
    }
    pub fn register_chrome_host(dir: &Path, exe: &Path) -> io::Result<()> {
        use margin_contract::{NATIVE_MESSAGING_HOST_NAME as HOST, PINNED_WEB_EXTENSION_ID as ID};
        let path = std::path::absolute(dir)?.join(format!("{HOST}.json"));
        let manifest = serde_json::json!({"name":HOST,"description":"Margin Desktop","path":std::path::absolute(exe)?,"type":"stdio","allowed_origins":[format!("chrome-extension://{ID}/")]});
        std::fs::create_dir_all(dir)?;
        std::fs::write(&path, serde_json::to_vec_pretty(&manifest)?)?;
        registry(
            &format!(r"Software\Google\Chrome\NativeMessagingHosts\{HOST}"),
            "",
            Some(&path.to_string_lossy()),
        )
    }
    #[cfg(test)]
    mod tests {
        use super::*;
        #[test]
        fn pipe_roundtrip() {
            let dir = std::path::PathBuf::from(format!("pipe-test-{}", std::process::id()));
            let _server = serve(&dir, |cmd| serde_json::to_value(cmd).unwrap()).unwrap();
            for req in [
                Request::Status,
                Request::Quick,
                Request::ChromeSyncRelay(Value::from("译\n".repeat(50000))),
            ] {
                assert_eq!(
                    request(&dir, &req).unwrap(),
                    serde_json::to_value(req).unwrap()
                )
            }
        }
        #[test]
        fn winshun_handoff_requires_ownership() {
            let dir = std::path::PathBuf::from(format!("handoff-test-{}", std::process::id()));
            let owner_dir = dir.clone();
            let (ready, start) = std::sync::mpsc::channel();
            let t = thread::spawn(move || {
                let guard = acquire_instance(&owner_dir, false).unwrap().unwrap();
                let (tx, rx) = std::sync::mpsc::channel();
                let server = serve(&owner_dir, move |cmd| {
                    if matches!(cmd, Request::Quit) {
                        tx.send(()).unwrap();
                    }
                    Value::Bool(true)
                })
                .unwrap();
                ready.send(()).unwrap();
                rx.recv_timeout(Duration::from_secs(4)).unwrap();
                drop(server);
                drop(guard);
            });
            start.recv_timeout(Duration::from_secs(2)).unwrap();
            let guard = acquire_instance(&dir, true).unwrap().unwrap();
            t.join().unwrap();
            drop(guard);
        }
        #[test]
        fn winshun_refuses_an_unreleased_mutex() {
            let dir = std::path::PathBuf::from(format!("no-handoff-{}", std::process::id()));
            let _guard = acquire_instance(&dir, false).unwrap().unwrap();
            let _server = serve(&dir, |_| Value::Bool(true)).unwrap();
            let error = thread::spawn(move || acquire_instance(&dir, true).err().map(|e| e.kind()))
                .join()
                .unwrap();
            assert_eq!(error, Some(io::ErrorKind::TimedOut));
        }
        #[test]
        fn exclusive_between_threads() {
            let dir = Path::new("margin-test-exclusive");
            let guard = acquire_instance(dir, false).unwrap().unwrap();
            assert!(
                thread::spawn(move || acquire_instance(dir, false).unwrap().is_none())
                    .join()
                    .unwrap()
            );
            drop(guard);
            assert!(acquire_instance(dir, false).unwrap().is_some());
        }
    }
}
pub use platform::*;
