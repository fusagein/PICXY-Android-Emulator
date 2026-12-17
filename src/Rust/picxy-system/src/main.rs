//! picxy-system — prints a single JSON object describing the host machine.
//!
//! Used by PICXY diagnostics and by the CI smoke tests. It has **no external
//! dependencies**: the Windows information comes from documented kernel32 APIs,
//! every other platform returns a minimal, honest snapshot.

use std::fmt::Write as _;

#[cfg(windows)]
mod win {
    use std::ffi::c_void;

    #[repr(C)]
    pub struct SystemInfo {
        pub arch: u16,
        pub reserved: u16,
        pub page_size: u32,
        pub min_app_addr: *mut c_void,
        pub max_app_addr: *mut c_void,
        pub active_processor_mask: usize,
        pub num_processors: u32,
        pub processor_type: u32,
        pub allocation_granularity: u32,
        pub processor_level: u16,
        pub processor_revision: u16,
    }

    #[repr(C)]
    pub struct MemoryStatusEx {
        pub length: u32,
        pub memory_load: u32,
        pub total_phys: u64,
        pub avail_phys: u64,
        pub total_page_file: u64,
        pub avail_page_file: u64,
        pub total_virtual: u64,
        pub avail_virtual: u64,
        pub avail_extended_virtual: u64,
    }

    #[link(name = "kernel32")]
    extern "system" {
        pub fn GetNativeSystemInfo(info: *mut SystemInfo);
        pub fn GlobalMemoryStatusEx(status: *mut MemoryStatusEx) -> i32;
        pub fn GetCurrentProcess() -> *mut c_void;
        pub fn IsProcessorFeaturePresent(feature: u32) -> i32;
    }

    pub const PF_VIRT_FIRMWARE_ENABLED: u32 = 21;
    pub const PF_HYPERVISOR_PRESENT: u32 = 37;

    pub fn snapshot() -> (u32, u64, u64, bool, bool, &'static str) {
        unsafe {
            let mut info: SystemInfo = std::mem::zeroed();
            GetNativeSystemInfo(&mut info);

            let mut status = MemoryStatusEx {
                length: std::mem::size_of::<MemoryStatusEx>() as u32,
                memory_load: 0,
                total_phys: 0,
                avail_phys: 0,
                total_page_file: 0,
                avail_page_file: 0,
                total_virtual: 0,
                avail_virtual: 0,
                avail_extended_virtual: 0,
            };
            GlobalMemoryStatusEx(&mut status);

            let arch = match info.arch {
                9 => "x64",
                12 => "arm64",
                0 => "x86",
                _ => "unknown",
            };
            let firmware_virt = IsProcessorFeaturePresent(PF_VIRT_FIRMWARE_ENABLED) != 0;
            let hypervisor = IsProcessorFeaturePresent(PF_HYPERVISOR_PRESENT) != 0;
            let _ = GetCurrentProcess();

            (
                info.num_processors,
                status.total_phys,
                status.avail_phys,
                firmware_virt,
                hypervisor,
                arch,
            )
        }
    }
}

fn json_escape(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    for ch in input.chars() {
        match ch {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if (c as u32) < 0x20 => {
                let _ = write!(out, "\\u{:04x}", c as u32);
            }
            c => out.push(c),
        }
    }
    out
}

fn os_name() -> String {
    std::env::consts::OS.to_string()
}

fn main() {
    #[cfg(windows)]
    let (cores, total_ram, avail_ram, firmware_virt, hypervisor, arch) = win::snapshot();

    #[cfg(not(windows))]
    let (cores, total_ram, avail_ram, firmware_virt, hypervisor, arch) = (
        std::thread::available_parallelism().map(|n| n.get() as u32).unwrap_or(1),
        0u64,
        0u64,
        false,
        false,
        std::env::consts::ARCH,
    );

    let mut json = String::new();
    json.push('{');
    let _ = write!(json, "\"tool\":\"picxy-system\",\"version\":\"{}\",", env!("CARGO_PKG_VERSION"));
    let _ = write!(json, "\"os\":\"{}\",", json_escape(&os_name()));
    let _ = write!(json, "\"arch\":\"{}\",", arch);
    let _ = write!(json, "\"logicalCores\":{},", cores);
    let _ = write!(json, "\"totalRamBytes\":{},", total_ram);
    let _ = write!(json, "\"availableRamBytes\":{},", avail_ram);
    let _ = write!(json, "\"virtualizationFirmwareEnabled\":{},", firmware_virt);
    let _ = write!(json, "\"hypervisorPresent\":{}", hypervisor);
    json.push('}');

    println!("{}", json);
}
