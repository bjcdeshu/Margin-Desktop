//! Compatible with .NET ProtectedData (CurrentUser, UTF-8 bytes with no NUL/BOM).
use base64::{engine::general_purpose::STANDARD, Engine};
use std::io;
pub const PREFIX: &str = "dpapi:v1:";
pub const ENTROPY: &[u8] = b"MarginDesktop.DPAPI.v1.SecretKeyScope";

pub fn protect(plain: &str) -> io::Result<String> {
    if plain.is_empty() {
        return Ok(String::new());
    }
    let bytes = crypt(plain.as_bytes(), true)?;
    Ok(format!("{PREFIX}{}", STANDARD.encode(bytes)))
}
/// Accept old plaintext on import only. Never return an encrypted token on failure.
pub fn unprotect(value: &str) -> io::Result<String> {
    let invalid = || io::Error::new(io::ErrorKind::InvalidData, "invalid protected value");
    let Some(encoded) = value.strip_prefix(PREFIX) else {
        if value.trim_start().starts_with("dpapi:") {
            return Err(invalid());
        }
        return Ok(value.into());
    };
    let cipher = STANDARD.decode(encoded).map_err(|_| invalid())?;
    if cipher.is_empty() {
        return Err(invalid());
    }
    String::from_utf8(crypt(&cipher, false)?).map_err(|_| invalid())
}
#[cfg(not(windows))]
fn crypt(_data: &[u8], _protect: bool) -> io::Result<Vec<u8>> {
    Err(io::Error::new(
        io::ErrorKind::Unsupported,
        "DPAPI needs Windows",
    ))
}
#[cfg(windows)]
fn crypt(data: &[u8], protect: bool) -> io::Result<Vec<u8>> {
    use std::ptr::{null, null_mut};
    use windows_sys::Win32::{
        Foundation::LocalFree,
        Security::Cryptography::{
            CryptProtectData, CryptUnprotectData, CRYPTPROTECT_UI_FORBIDDEN,
            CRYPT_INTEGER_BLOB as Blob,
        },
    };
    let input = Blob {
        cbData: data
            .len()
            .try_into()
            .map_err(|_| io::ErrorKind::InvalidInput)?,
        pbData: data.as_ptr().cast_mut(),
    };
    let entropy = Blob {
        cbData: ENTROPY.len() as u32,
        pbData: ENTROPY.as_ptr().cast_mut(),
    };
    let mut output = Blob {
        cbData: 0,
        pbData: null_mut(),
    };
    // SAFETY: DPAPI reads both input blobs during this call only and allocates
    // output with LocalAlloc. Omit LOCAL_MACHINE to bind to the current user.
    unsafe {
        let ok = if protect {
            CryptProtectData(
                &input,
                null(),
                &entropy,
                null(),
                null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut output,
            )
        } else {
            CryptUnprotectData(
                &input,
                null_mut(),
                &entropy,
                null(),
                null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut output,
            )
        };
        if ok == 0 {
            return Err(io::Error::last_os_error());
        }
        if output.pbData.is_null() {
            return Err(io::ErrorKind::InvalidData.into());
        }
        let bytes = std::slice::from_raw_parts_mut(output.pbData, output.cbData as usize);
        let result = bytes.to_vec();
        if !protect {
            for byte in bytes {
                std::ptr::write_volatile(byte, 0)
            }
        }
        LocalFree(output.pbData.cast());
        Ok(result)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn no_foreign_token() {
        for v in ["dpapi:v1:!!!", "dpapi:v1:QQ==", "dpapi:v3:x"] {
            assert!(unprotect(v).is_err())
        }
    }
    #[cfg(windows)]
    #[test]
    fn v1_dotnet_interop() {
        use std::{path::PathBuf, process::Command};
        // Independent producer: .NET Framework's ProtectedData, not crypt() above.
        // No real settings or keys are read. Only a fixed synthetic value is used.
        let ps = PathBuf::from(std::env::var_os("SystemRoot").unwrap())
            .join(r"System32\WindowsPowerShell\v1.0\powershell.exe");
        if !ps.is_file() {
            return;
        }
        let out = Command::new(ps)
            .args([
                "-NoProfile",
                "-NonInteractive",
                "-Command",
                r#"
            $ErrorActionPreference='Stop'
            Add-Type -AssemblyName System.Security
            $bytes=[Text.Encoding]::UTF8.GetBytes('v1-fixture')
            $entropy=[Text.Encoding]::UTF8.GetBytes('MarginDesktop.DPAPI.v1.SecretKeyScope')
            $cipher=[Security.Cryptography.ProtectedData]::Protect($bytes,$entropy,'CurrentUser')
            'dpapi:v1:'+[Convert]::ToBase64String($cipher)
        "#,
            ])
            .output()
            .unwrap();
        assert!(out.status.success());
        assert_eq!(
            unprotect(std::str::from_utf8(&out.stdout).unwrap().trim()).unwrap(),
            "v1-fixture"
        );
    }
    #[cfg(windows)]
    #[test]
    fn v1_roundtrip() {
        assert_eq!(ENTROPY, "MarginDesktop.DPAPI.v1.SecretKeyScope".as_bytes());
        let v = protect("令牌✓").unwrap();
        assert!(v.starts_with("dpapi:v1:"));
        assert_eq!(unprotect(&v).unwrap(), "令牌✓");
    }
}
