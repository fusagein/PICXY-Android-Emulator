//! picxy-security — integrity helpers with no third-party crates.
//!
//! Commands:
//!   picxy-security sha256 <file> [<file> ...]        print "sha256  path" per file
//!   picxy-security verify <sha256> <file>            exit 0 when the digest matches, 1 otherwise
//!   picxy-security manifest-verify <manifest.json> <root>   verify "path": "sha256" pairs
//!   picxy-security signature <file>                  report Authenticode status (Windows only)
//!
//! The SHA-256 implementation follows FIPS 180-4 and is covered by the NIST test
//! vectors in the unit tests below.

use std::fmt::Write as _;
use std::fs::File;
use std::io::{BufRead, BufReader, Read};
use std::path::{Path, PathBuf};

// ───────────────────────────── SHA-256 ─────────────────────────────

const K: [u32; 64] = [
    0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
    0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
    0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
    0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
    0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
    0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
    0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
    0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
];

#[derive(Clone)]
pub struct Sha256 {
    state: [u32; 8],
    buffer: [u8; 64],
    buffer_len: usize,
    total_len: u64,
}

impl Sha256 {
    pub fn new() -> Self {
        Sha256 {
            state: [
                0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab,
                0x5be0cd19,
            ],
            buffer: [0u8; 64],
            buffer_len: 0,
            total_len: 0,
        }
    }

    pub fn update(&mut self, data: &[u8]) {
        self.total_len = self.total_len.wrapping_add(data.len() as u64);
        let mut offset = 0usize;

        if self.buffer_len > 0 {
            let take = (64 - self.buffer_len).min(data.len());
            self.buffer[self.buffer_len..self.buffer_len + take].copy_from_slice(&data[..take]);
            self.buffer_len += take;
            offset += take;
            if self.buffer_len == 64 {
                let block = self.buffer;
                self.compress(&block);
                self.buffer_len = 0;
            }
        }

        while offset + 64 <= data.len() {
            let mut block = [0u8; 64];
            block.copy_from_slice(&data[offset..offset + 64]);
            self.compress(&block);
            offset += 64;
        }

        if offset < data.len() {
            let rest = data.len() - offset;
            self.buffer[..rest].copy_from_slice(&data[offset..]);
            self.buffer_len = rest;
        }
    }

    fn compress(&mut self, block: &[u8; 64]) {
        let mut w = [0u32; 64];
        for i in 0..16 {
            w[i] = u32::from_be_bytes([
                block[i * 4],
                block[i * 4 + 1],
                block[i * 4 + 2],
                block[i * 4 + 3],
            ]);
        }
        for i in 16..64 {
            let s0 = w[i - 15].rotate_right(7) ^ w[i - 15].rotate_right(18) ^ (w[i - 15] >> 3);
            let s1 = w[i - 2].rotate_right(17) ^ w[i - 2].rotate_right(19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16]
                .wrapping_add(s0)
                .wrapping_add(w[i - 7])
                .wrapping_add(s1);
        }

        let mut a = self.state[0];
        let mut b = self.state[1];
        let mut c = self.state[2];
        let mut d = self.state[3];
        let mut e = self.state[4];
        let mut f = self.state[5];
        let mut g = self.state[6];
        let mut h = self.state[7];

        for i in 0..64 {
            let s1 = e.rotate_right(6) ^ e.rotate_right(11) ^ e.rotate_right(25);
            let ch = (e & f) ^ ((!e) & g);
            let temp1 = h
                .wrapping_add(s1)
                .wrapping_add(ch)
                .wrapping_add(K[i])
                .wrapping_add(w[i]);
            let s0 = a.rotate_right(2) ^ a.rotate_right(13) ^ a.rotate_right(22);
            let maj = (a & b) ^ (a & c) ^ (b & c);
            let temp2 = s0.wrapping_add(maj);

            h = g;
            g = f;
            f = e;
            e = d.wrapping_add(temp1);
            d = c;
            c = b;
            b = a;
            a = temp1.wrapping_add(temp2);
        }

        self.state[0] = self.state[0].wrapping_add(a);
        self.state[1] = self.state[1].wrapping_add(b);
        self.state[2] = self.state[2].wrapping_add(c);
        self.state[3] = self.state[3].wrapping_add(d);
        self.state[4] = self.state[4].wrapping_add(e);
        self.state[5] = self.state[5].wrapping_add(f);
        self.state[6] = self.state[6].wrapping_add(g);
        self.state[7] = self.state[7].wrapping_add(h);
    }

    pub fn finalize(mut self) -> [u8; 32] {
        let bit_len = self.total_len.wrapping_mul(8);
        self.update(&[0x80]);
        while self.buffer_len != 56 {
            self.update(&[0x00]);
        }
        self.update(&bit_len.to_be_bytes());

        let mut out = [0u8; 32];
        for (i, word) in self.state.iter().enumerate() {
            out[i * 4..i * 4 + 4].copy_from_slice(&word.to_be_bytes());
        }
        out
    }
}

fn to_hex(bytes: &[u8]) -> String {
    let mut s = String::with_capacity(bytes.len() * 2);
    for b in bytes {
        let _ = write!(s, "{:02x}", b);
    }
    s
}

fn sha256_file(path: &Path) -> std::io::Result<String> {
    let mut file = File::open(path)?;
    let mut hasher = Sha256::new();
    let mut buffer = vec![0u8; 1 << 16];
    loop {
        let read = file.read(&mut buffer)?;
        if read == 0 {
            break;
        }
        hasher.update(&buffer[..read]);
    }
    Ok(to_hex(&hasher.finalize()))
}

// ────────────────────────── Authenticode (Windows) ──────────────────────────

#[cfg(windows)]
fn signature_status(path: &Path) -> String {
    // WinVerifyTrust via wintrust.dll — no third-party crates, no admin rights.
    use std::ffi::OsStr;
    use std::os::windows::ffi::OsStrExt;

    #[repr(C)]
    struct Guid {
        data1: u32,
        data2: u16,
        data3: u16,
        data4: [u8; 8],
    }

    #[repr(C)]
    struct WinTrustFileInfo {
        cb_struct: u32,
        file_path: *const u16,
        file_handle: *mut core::ffi::c_void,
        known_subject: *mut core::ffi::c_void,
        revoked: *mut core::ffi::c_void,
    }

    #[repr(C)]
    struct WinTrustData {
        cb_struct: u32,
        policy_callback_data: *mut core::ffi::c_void,
        sip_client_data: *mut core::ffi::c_void,
        ui_choice: u32,
        revocation_checks: u32,
        revocation_retrieval_timeout: u32,
        file_info: *mut WinTrustFileInfo,
        state_action: u32,
        state_data: *mut core::ffi::c_void,
        url_reference: *mut u16,
        prov_flags: u32,
        ui_context: u32,
        signature_settings: *mut core::ffi::c_void,
    }

    #[link(name = "wintrust")]
    extern "system" {
        fn WinVerifyTrust(
            hwnd: *mut core::ffi::c_void,
            action_id: *mut Guid,
            data: *mut WinTrustData,
        ) -> i32;
    }

    const WTD_UI_NONE: u32 = 2;
    const WTD_REVOKE_NONE: u32 = 0;
    const WTD_STATEACTION_VERIFY: u32 = 1;
    const WTD_CHOICE_FILE: u32 = 1;
    const WTD_REVOCATION_CHECK_NONE: u32 = 0x00000010;

    let mut wide: Vec<u16> = OsStr::new(path).encode_wide().collect();
    wide.push(0);

    let mut file_info = WinTrustFileInfo {
        cb_struct: std::mem::size_of::<WinTrustFileInfo>() as u32,
        file_path: wide.as_ptr(),
        file_handle: std::ptr::null_mut(),
        known_subject: std::ptr::null_mut(),
        revoked: std::ptr::null_mut(),
    };

    let mut data = WinTrustData {
        cb_struct: std::mem::size_of::<WinTrustData>() as u32,
        policy_callback_data: std::ptr::null_mut(),
        sip_client_data: std::ptr::null_mut(),
        ui_choice: WTD_UI_NONE,
        revocation_checks: WTD_REVOKE_NONE,
        revocation_retrieval_timeout: 0,
        file_info: &mut file_info,
        state_action: WTD_STATEACTION_VERIFY,
        state_data: std::ptr::null_mut(),
        url_reference: std::ptr::null_mut(),
        prov_flags: WTD_REVOCATION_CHECK_NONE,
        ui_context: 0,
        signature_settings: std::ptr::null_mut(),
    };

    let mut action = Guid {
        data1: 0x00AAC56B,
        data2: 0xCD44,
        data3: 0x11D0,
        data4: [0x8C, 0xC2, 0x00, 0xC0, 0x4F, 0xC2, 0x95, 0xEE],
    };

    let result = unsafe { WinVerifyTrust(std::ptr::null_mut(), &mut action, &mut data) };
    if result == 0 {
        "trusted".to_string()
    } else {
        format!("untrusted(0x{:08x})", result as u32)
    }
}

#[cfg(not(windows))]
fn signature_status(_path: &Path) -> String {
    "unavailable-on-this-platform".to_string()
}

// ─────────────────────────────── CLI ───────────────────────────────

fn usage() -> ! {
    eprintln!(
        "picxy-security {}\n\nUsage:\n  picxy-security sha256 <file> [...]\n  picxy-security verify <sha256-hex> <file>\n  picxy-security manifest-verify <manifest.txt> <root-dir>\n  picxy-security signature <file>\n\nmanifest.txt format: one '<sha256><space><relative-path>' entry per line.",
        env!("CARGO_PKG_VERSION")
    );
    std::process::exit(2);
}

fn main() {
    let args: Vec<String> = std::env::args().collect();
    if args.len() < 2 {
        usage();
    }

    match args[1].as_str() {
        "sha256" => {
            if args.len() < 3 {
                usage();
            }
            let mut failed = false;
            for path in &args[2..] {
                match sha256_file(Path::new(path)) {
                    Ok(hash) => println!("{}  {}", hash, path),
                    Err(error) => {
                        eprintln!("error: {}: {}", path, error);
                        failed = true;
                    }
                }
            }
            std::process::exit(if failed { 1 } else { 0 });
        }
        "verify" => {
            if args.len() != 4 {
                usage();
            }
            let expected = args[2].to_lowercase();
            match sha256_file(Path::new(&args[3])) {
                Ok(actual) => {
                    if actual == expected {
                        println!("ok {}", actual);
                    } else {
                        println!("mismatch expected={} actual={}", expected, actual);
                        std::process::exit(1);
                    }
                }
                Err(error) => {
                    eprintln!("error: {}: {}", args[3], error);
                    std::process::exit(1);
                }
            }
        }
        "manifest-verify" => {
            if args.len() != 4 {
                usage();
            }
            let manifest = PathBuf::from(&args[2]);
            let root = PathBuf::from(&args[3]);
            let file = match File::open(&manifest) {
                Ok(f) => f,
                Err(e) => {
                    eprintln!("error: cannot open manifest: {}", e);
                    std::process::exit(1);
                }
            };
            let mut checked = 0;
            let mut bad = 0;
            for line in BufReader::new(file).lines().map_while(Result::ok) {
                let line = line.trim();
                if line.is_empty() || line.starts_with('#') {
                    continue;
                }
                let mut parts = line.splitn(2, char::is_whitespace);
                let (Some(expected), Some(rel)) = (parts.next(), parts.next()) else {
                    continue;
                };
                let path = root.join(rel.trim());
                checked += 1;
                match sha256_file(&path) {
                    Ok(actual) if actual.eq_ignore_ascii_case(expected) => {}
                    Ok(actual) => {
                        bad += 1;
                        println!("mismatch {} expected={} actual={}", rel.trim(), expected, actual);
                    }
                    Err(e) => {
                        bad += 1;
                        println!("missing {} ({})", rel.trim(), e);
                    }
                }
            }
            println!("checked={} mismatched={}", checked, bad);
            std::process::exit(if bad == 0 { 0 } else { 1 });
        }
        "signature" => {
            if args.len() != 3 {
                usage();
            }
            println!("{} {}", args[2], signature_status(Path::new(&args[2])));
        }
        "--version" => println!("picxy-security {}", env!("CARGO_PKG_VERSION")),
        _ => usage(),
    }
}

// ─────────────────────────────── Tests ───────────────────────────────

#[cfg(test)]
mod tests {
    use super::*;

    fn digest(input: &[u8]) -> String {
        let mut hasher = Sha256::new();
        hasher.update(input);
        to_hex(&hasher.finalize())
    }

    #[test]
    fn nist_empty_vector() {
        assert_eq!(
            digest(b""),
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
        );
    }

    #[test]
    fn nist_abc_vector() {
        assert_eq!(
            digest(b"abc"),
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        );
    }

    #[test]
    fn nist_two_block_vector() {
        assert_eq!(
            digest(b"abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq"),
            "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1"
        );
    }

    #[test]
    fn streaming_matches_one_shot() {
        let data: Vec<u8> = (0..10_000u32).map(|i| (i % 251) as u8).collect();
        let one_shot = digest(&data);

        let mut hasher = Sha256::new();
        for chunk in data.chunks(37) {
            hasher.update(chunk);
        }
        assert_eq!(to_hex(&hasher.finalize()), one_shot);
    }
}
