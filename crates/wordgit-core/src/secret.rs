//! Protection of secrets the kernel stores for the user (the AI service's API key).
//!
//! On Windows the secret is encrypted with DPAPI for the current user (`CryptProtectData`), so the
//! stored value is useless to other accounts and on other computers. Other systems have no common
//! user keyring reachable without extra dependencies; there the value is only encoded and the
//! settings file holding it is created readable by the owner alone (mode 0600).
//!
//! Stored form: `dpapi:<base64>` or `plain:<base64>`.

use crate::{Error, Result};
use base64::Engine;

const ENGINE: base64::engine::GeneralPurpose = base64::engine::general_purpose::STANDARD;

/// How [`protect`] stores secrets on this system: `"dpapi"` or `"file"`.
pub fn scheme() -> &'static str {
    if cfg!(windows) {
        "dpapi"
    } else {
        "file"
    }
}

pub fn protect(plain: &str) -> Result<String> {
    if plain.is_empty() {
        return Ok(String::new());
    }
    #[cfg(windows)]
    {
        Ok(format!("dpapi:{}", ENGINE.encode(dpapi::protect(plain.as_bytes())?)))
    }
    #[cfg(not(windows))]
    {
        Ok(format!("plain:{}", ENGINE.encode(plain.as_bytes())))
    }
}

pub fn unprotect(stored: &str) -> Result<String> {
    let stored = stored.trim();
    if stored.is_empty() {
        return Ok(String::new());
    }
    let unreadable = || Error::data(t!("secret.unreadable"));
    let (kind, data) = stored.split_once(':').ok_or_else(unreadable)?;
    let bytes = ENGINE.decode(data).map_err(|_| unreadable())?;
    let plain = match kind {
        #[cfg(windows)]
        "dpapi" => dpapi::unprotect(&bytes)?,
        "plain" => bytes,
        _ => return Err(unreadable()),
    };
    String::from_utf8(plain).map_err(|_| unreadable())
}

#[cfg(windows)]
mod dpapi {
    use crate::{Error, Result};
    use windows_sys::Win32::Foundation::{LocalFree, HLOCAL};
    use windows_sys::Win32::Security::Cryptography::{CryptProtectData, CryptUnprotectData, CRYPTPROTECT_UI_FORBIDDEN, CRYPT_INTEGER_BLOB};

    const ENTROPY: &[u8] = b"WordGit.Kernel.Secret.v1";

    fn blob(bytes: &[u8]) -> CRYPT_INTEGER_BLOB {
        CRYPT_INTEGER_BLOB { cbData: bytes.len() as u32, pbData: bytes.as_ptr() as *mut u8 }
    }

    fn take(output: CRYPT_INTEGER_BLOB) -> Vec<u8> {
        // SAFETY: DPAPI returned `cbData` bytes at `pbData`, allocated with LocalAlloc.
        unsafe {
            let bytes = std::slice::from_raw_parts(output.pbData, output.cbData as usize).to_vec();
            LocalFree(output.pbData as HLOCAL);
            bytes
        }
    }

    pub fn protect(plain: &[u8]) -> Result<Vec<u8>> {
        let input = blob(plain);
        let entropy = blob(ENTROPY);
        let mut output = CRYPT_INTEGER_BLOB { cbData: 0, pbData: std::ptr::null_mut() };
        // SAFETY: all blobs point to live buffers for the duration of the call.
        let ok = unsafe {
            CryptProtectData(&input, std::ptr::null(), &entropy, std::ptr::null(), std::ptr::null(), CRYPTPROTECT_UI_FORBIDDEN, &mut output)
        };
        if ok == 0 {
            return Err(Error::Io(std::io::Error::other(t!("secret.protectFailed"))));
        }
        Ok(take(output))
    }

    pub fn unprotect(encrypted: &[u8]) -> Result<Vec<u8>> {
        let input = blob(encrypted);
        let entropy = blob(ENTROPY);
        let mut output = CRYPT_INTEGER_BLOB { cbData: 0, pbData: std::ptr::null_mut() };
        // SAFETY: as above.
        let ok = unsafe {
            CryptUnprotectData(&input, std::ptr::null_mut(), &entropy, std::ptr::null(), std::ptr::null(), CRYPTPROTECT_UI_FORBIDDEN, &mut output)
        };
        if ok == 0 {
            return Err(Error::data(t!("secret.unreadable")));
        }
        Ok(take(output))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn round_trips_secrets() {
        let stored = protect("sk-test-0123456789").unwrap();
        assert!(stored.starts_with(if cfg!(windows) { "dpapi:" } else { "plain:" }));
        assert!(!stored.contains("sk-test"));
        assert_eq!(unprotect(&stored).unwrap(), "sk-test-0123456789");
        assert_eq!(protect("").unwrap(), "");
        assert_eq!(unprotect("").unwrap(), "");
        assert!(unprotect("bogus").is_err());
    }
}
