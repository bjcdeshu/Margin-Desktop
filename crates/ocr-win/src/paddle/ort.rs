//! ONNX Runtime C API v14. The DLL owns the vtable; every ORT handle retains
//! that DLL, including during early returns while creating the second session.
use super::Files;
use crate::unavailable;
use libloading::os::windows::Library;
use margin_contract::MarginError;
use std::{
    ffi::{c_char, c_void, CStr, CString},
    os::windows::ffi::OsStrExt,
    path::Path,
    ptr::null_mut,
    rc::Rc,
};
use windows_sys::Win32::System::LibraryLoader::{
    LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR, LOAD_LIBRARY_SEARCH_SYSTEM32,
};

// Fail closed to Windows.Media.Ocr if the OS does not support restricted search.
// A legacy LoadLibrary retry would re-enable the process search path (including CWD).
const DLL_FLAGS: u32 = LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32;

#[test]
fn dependencies_only_from_runtime_directory_and_system32() {
    assert_eq!(DLL_FLAGS, 0x100 | 0x800);
}

type P = *mut c_void;
type Status = P;
type Release = unsafe extern "system" fn(P);
type GetName = unsafe extern "system" fn(P, usize, P, *mut *mut c_char) -> Status;
type Result<T> = std::result::Result<T, MarginError>;
fn invalid() -> MarginError {
    unavailable("WinShun ONNX Runtime v14 or model incompatible")
}

// Slots from onnxruntime_c_api.h (append-only OrtApi). All pointer lengths
// are size_t, shape values int64_t, model paths UTF-16 and names UTF-8.
macro_rules! ort_api {
    ($($slot:literal $name:ident : $ty:ty;)+) => {
        struct Api { _dll: Library, $($name: $ty,)+ }
        impl Api {
            fn load(path: &Path) -> Result<Rc<Self>> {
                type GetApi = unsafe extern "system" fn(u32) -> *const P;
                type GetBase = unsafe extern "system" fn() -> *const GetApi;
                // SAFETY: only load the verified absolute runtime path. OrtGetApiBase
                // returns a static OrtApiBase whose first field is GetApi. A non-null
                // v14 table guarantees every entry below, with the exact listed ABI.
                unsafe {
                    let dll = Library::load_with_flags(path, DLL_FLAGS)
                        .map_err(|_| invalid())?;
                    let base = dll.get::<GetBase>(b"OrtGetApiBase\0").map_err(|_| invalid())?();
                    let table = base.as_ref().ok_or_else(invalid)?(14);
                    if table.is_null() { return Err(invalid()) }
                    $(
                        let $name = *table.add($slot);
                        if $name.is_null() { return Err(invalid()) }
                        let $name = std::mem::transmute::<P, $ty>($name);
                    )+
                    Ok(Rc::new(Self { _dll: dll, $($name,)+ }))
                }
            }
        }
    }
}
ort_api! {
 3 create_env:unsafe extern "system" fn(i32,*const c_char,*mut P)->Status;
 7 create_session:unsafe extern "system" fn(P,*const u16,P,*mut P)->Status;
 9 run:unsafe extern "system" fn(P,P,*const *const c_char,*const P,usize,*const *const c_char,usize,*mut P)->Status;
 10 options:unsafe extern "system" fn(*mut P)->Status;
 17 disable_pattern:unsafe extern "system" fn(P)->Status;
 19 disable_arena:unsafe extern "system" fn(P)->Status;
 23 graph_level:unsafe extern "system" fn(P,i32)->Status;
 24 intra:unsafe extern "system" fn(P,i32)->Status;
 25 inter:unsafe extern "system" fn(P,i32)->Status;
 36 input_name:GetName;
 37 output_name:GetName;
 49 tensor:unsafe extern "system" fn(P,P,usize,*const i64,usize,i32,*mut P)->Status;
 51 data:unsafe extern "system" fn(P,*mut P)->Status;
 60 element_type:unsafe extern "system" fn(P,*mut i32)->Status;
 61 rank:unsafe extern "system" fn(P,*mut usize)->Status;
 62 dims:unsafe extern "system" fn(P,*mut i64,usize)->Status;
 65 shape:unsafe extern "system" fn(P,*mut P)->Status;
 69 cpu_info:unsafe extern "system" fn(i32,i32,*mut P)->Status;
 76 free:unsafe extern "system" fn(P,P)->Status;
 78 allocator:unsafe extern "system" fn(*mut P)->Status;
 92 release_env:Release;
 93 release_status:Release;
 94 release_info:Release;
 95 release_session:Release;
 96 release_value:Release;
 99 release_shape:Release;
 100 release_options:Release;
 111 metadata:unsafe extern "system" fn(P,*mut P)->Status;
 116 lookup:unsafe extern "system" fn(P,P,*const c_char,*mut *mut c_char)->Status;
 118 release_meta:Release;
 130 config:unsafe extern "system" fn(P,*const c_char,*const c_char)->Status;
}
struct Handle {
    ptr: P,
    release: Release,
    _api: Rc<Api>,
}
impl Drop for Handle {
    fn drop(&mut self) {
        // SAFETY: owned non-null successful out-param paired with its release slot.
        unsafe { (self.release)(self.ptr) }
    }
}
impl Api {
    fn check(&self, status: Status) -> Result<()> {
        if status.is_null() {
            Ok(())
        } else {
            // SAFETY: all non-null statuses returned by this API belong to the caller.
            unsafe { (self.release_status)(status) };
            Err(invalid())
        }
    }
    fn owned(
        self: &Rc<Self>,
        release: Release,
        init: impl FnOnce(*mut P) -> Status,
    ) -> Result<Handle> {
        let mut ptr = null_mut();
        self.check(init(&mut ptr))?;
        if ptr.is_null() {
            return Err(invalid());
        }
        Ok(Handle {
            ptr,
            release,
            _api: self.clone(),
        })
    }
    fn copy_string(
        &self,
        alloc: P,
        get: impl FnOnce(*mut *mut c_char) -> Status,
    ) -> Result<CString> {
        let mut p = null_mut();
        self.check(get(&mut p))?;
        if p.is_null() {
            return Err(invalid());
        }
        // SAFETY: successful ORT name/lookup calls return allocator-owned NUL-terminated strings.
        unsafe {
            let s = CStr::from_ptr(p).to_owned();
            self.check((self.free)(alloc, p.cast()))?;
            Ok(s)
        }
    }
}
struct Session {
    handle: Handle,
    input: CString,
    output: CString,
}
pub(super) struct Sessions {
    det: Session,
    rec: Session,
    pub vocab: Vec<String>,
}
pub(super) struct Runtime {
    api: Rc<Api>,
    env: Handle,
    mem: Handle,
    alloc: P,
}
impl Runtime {
    pub fn load(files: &Files) -> Result<Self> {
        let api = Api::load(&files.dll)?;
        // SAFETY: each out-pointer is valid for one handle. The default allocator is borrowed.
        unsafe {
            let env = api.owned(api.release_env, |out| {
                (api.create_env)(3, c"MarginPPOCRv6".as_ptr(), out)
            })?;
            let mem = api.owned(api.release_info, |out| (api.cpu_info)(0, 0, out))?;
            let mut alloc = null_mut();
            api.check((api.allocator)(&mut alloc))?;
            if alloc.is_null() {
                return Err(invalid());
            }
            Ok(Self {
                api,
                env,
                mem,
                alloc,
            })
        }
    }
    pub fn sessions(&self, files: &Files) -> Result<Sessions> {
        let a = &self.api;
        // SAFETY: options and env outlive both session creation calls. All borrowed
        // strings stay live for the calls; copy_string frees native buffers immediately.
        unsafe {
            let opts = a.owned(a.release_options, |p| (a.options)(p))?;
            let o = opts.ptr;
            a.check((a.disable_pattern)(o))?;
            a.check((a.disable_arena)(o))?;
            a.check((a.graph_level)(o, 99))?;
            a.check((a.intra)(
                o,
                std::thread::available_parallelism().map_or(1, |n| n.get().min(4)) as i32,
            ))?;
            a.check((a.inter)(o, 1))?;
            for k in [
                c"session.intra_op.allow_spinning",
                c"session.inter_op.allow_spinning",
            ] {
                a.check((a.config)(o, k.as_ptr(), c"0".as_ptr()))?;
            }
            let session = |path: &Path| -> Result<Session> {
                let wide: Vec<_> = path.as_os_str().encode_wide().chain([0]).collect();
                let handle = a.owned(a.release_session, |p| {
                    (a.create_session)(self.env.ptr, wide.as_ptr(), o, p)
                })?;
                let name =
                    |get: GetName| a.copy_string(self.alloc, |p| get(handle.ptr, 0, self.alloc, p));
                let input = name(a.input_name)?;
                let output = name(a.output_name)?;
                Ok(Session {
                    handle,
                    input,
                    output,
                })
            };
            let det = session(&files.det)?;
            let rec = session(&files.rec)?;
            let meta = a.owned(a.release_meta, |p| (a.metadata)(rec.handle.ptr, p))?;
            let chars = a.copy_string(self.alloc, |p| {
                (a.lookup)(meta.ptr, self.alloc, c"character".as_ptr(), p)
            })?;
            let chars = chars
                .to_str()
                .map_err(|_| invalid())?
                .trim_end_matches(['\n', '\r']);
            let vocab: Vec<_> = std::iter::once("")
                .chain(chars.lines())
                .chain([" "])
                .map(str::to_owned)
                .collect();
            if vocab.len() < 1000 {
                return Err(invalid());
            }
            Ok(Sessions { det, rec, vocab })
        }
    }
    pub fn run(
        &self,
        s: &Sessions,
        det: bool,
        input: &mut [f32],
        w: usize,
        h: usize,
    ) -> Result<(Vec<f32>, Vec<i64>)> {
        let a = &self.api;
        let session = if det { &s.det } else { &s.rec };
        let shape = [1, 3, h as i64, w as i64];
        if w.checked_mul(h).and_then(|n| n.checked_mul(3)) != Some(input.len()) {
            return Err(invalid());
        }
        // SAFETY: Run is synchronous. Input storage and both CString names outlive
        // all OrtValues. We check tensor type, rank, product and pointer before copying.
        unsafe {
            let tensor = a.owned(a.release_value, |p| {
                (a.tensor)(
                    self.mem.ptr,
                    input.as_mut_ptr().cast(),
                    std::mem::size_of_val(input),
                    shape.as_ptr(),
                    4,
                    1,
                    p,
                )
            })?;
            let output = a.owned(a.release_value, |p| {
                (a.run)(
                    session.handle.ptr,
                    null_mut(),
                    &session.input.as_ptr(),
                    &tensor.ptr,
                    1,
                    &session.output.as_ptr(),
                    1,
                    p,
                )
            })?;
            let info = a.owned(a.release_shape, |p| (a.shape)(output.ptr, p))?;
            let mut ty = 0;
            let mut rank = 0;
            a.check((a.element_type)(info.ptr, &mut ty))?;
            a.check((a.rank)(info.ptr, &mut rank))?;
            if ty != 1 || !(1..=4).contains(&rank) {
                return Err(invalid());
            }
            let mut dims = vec![0; rank];
            a.check((a.dims)(info.ptr, dims.as_mut_ptr(), rank))?;
            let n = dims
                .iter()
                .try_fold(1usize, |n, &d| n.checked_mul(usize::try_from(d).ok()?))
                .filter(|n| (1..=64_000_000).contains(n))
                .ok_or_else(invalid)?;
            let mut ptr = null_mut();
            a.check((a.data)(output.ptr, &mut ptr))?;
            if ptr.is_null() {
                return Err(invalid());
            }
            Ok((
                std::slice::from_raw_parts(ptr.cast::<f32>(), n).to_vec(),
                dims,
            ))
        }
    }
}
