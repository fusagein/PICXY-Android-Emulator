//! picxy-monitor — samples CPU time and working set of the given process ids.
//!
//! Usage: `picxy-monitor --pid 1234 --pid 5678 --interval-ms 1000 --samples 1`
//! Output: one JSON object per sample, newline-delimited.
//!
//! CPU percentage is computed from the delta of (kernel + user) process time
//! between two samples, normalised by the sample interval and the logical core
//! count — the same definition used by Windows Task Manager for "CPU %".

use std::collections::HashMap;
use std::time::{Duration, Instant};

#[cfg(windows)]
mod win {
    use std::ffi::c_void;

    #[repr(C)]
    #[derive(Clone, Copy)]
    pub struct FileTime {
        pub low: u32,
        pub high: u32,
    }

    #[repr(C)]
    #[derive(Clone, Copy)]
    pub struct ProcessMemoryCounters {
        pub cb: u32,
        pub page_fault_count: u32,
        pub peak_working_set_size: usize,
        pub working_set_size: usize,
        pub quota_peak_paged_pool_usage: usize,
        pub quota_paged_pool_usage: usize,
        pub quota_peak_non_paged_pool_usage: usize,
        pub quota_non_paged_pool_usage: usize,
        pub pagefile_usage: usize,
        pub peak_pagefile_usage: usize,
    }

    #[link(name = "kernel32")]
    extern "system" {
        pub fn OpenProcess(access: u32, inherit: i32, pid: u32) -> *mut c_void;
        pub fn CloseHandle(handle: *mut c_void) -> i32;
        pub fn GetProcessTimes(
            handle: *mut c_void,
            creation: *mut FileTime,
            exit: *mut FileTime,
            kernel: *mut FileTime,
            user: *mut FileTime,
        ) -> i32;
    }

    // GetProcessMemoryInfo is exported by psapi.dll, not kernel32.dll.
    #[link(name = "psapi")]
    extern "system" {
        pub fn GetProcessMemoryInfo(
            handle: *mut c_void,
            counters: *mut ProcessMemoryCounters,
            cb: u32,
        ) -> i32;
    }

    pub const PROCESS_QUERY_LIMITED_INFORMATION: u32 = 0x1000;
    pub const PROCESS_VM_READ: u32 = 0x0010;

    pub struct Sample {
        pub cpu_ms: f64,
        pub working_set: u64,
    }

    pub fn sample(pid: u32) -> Option<Sample> {
        unsafe {
            let handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_VM_READ, 0, pid);
            if handle.is_null() {
                return None;
            }
            let mut creation: FileTime = std::mem::zeroed();
            let mut exit: FileTime = std::mem::zeroed();
            let mut kernel: FileTime = std::mem::zeroed();
            let mut user: FileTime = std::mem::zeroed();
            let ok = GetProcessTimes(handle, &mut creation, &mut exit, &mut kernel, &mut user) != 0;

            let mut counters: ProcessMemoryCounters = std::mem::zeroed();
            counters.cb = std::mem::size_of::<ProcessMemoryCounters>() as u32;
            let mem_ok = GetProcessMemoryInfo(handle, &mut counters, counters.cb) != 0;

            CloseHandle(handle);
            if !ok {
                return None;
            }
            let to_ms = |t: FileTime| ((t.high as u64) << 32 | t.low as u64) as f64 / 10_000.0;
            Some(Sample {
                cpu_ms: to_ms(kernel) + to_ms(user),
                working_set: if mem_ok { counters.working_set_size as u64 } else { 0 },
            })
        }
    }

    pub fn logical_cores() -> f64 {
        std::thread::available_parallelism().map(|n| n.get() as f64).unwrap_or(1.0)
    }
}

#[cfg(not(windows))]
mod win {
    pub struct Sample {
        pub cpu_ms: f64,
        pub working_set: u64,
    }

    /// Non-Windows builds cannot query another process without libc bindings; report zero
    /// rather than inventing a value.
    pub fn sample(_pid: u32) -> Option<Sample> {
        None
    }

    pub fn logical_cores() -> f64 {
        std::thread::available_parallelism().map(|n| n.get() as f64).unwrap_or(1.0)
    }
}

fn parse_args() -> (Vec<u32>, u64, u32) {
    let mut pids = Vec::new();
    let mut interval_ms: u64 = 1000;
    let mut samples: u32 = 1;
    let args: Vec<String> = std::env::args().collect();
    let mut i = 1;
    while i < args.len() {
        match args[i].as_str() {
            "--pid" if i + 1 < args.len() => {
                if let Ok(pid) = args[i + 1].parse() {
                    pids.push(pid);
                }
                i += 2;
            }
            "--interval-ms" if i + 1 < args.len() => {
                interval_ms = args[i + 1].parse().unwrap_or(1000).clamp(250, 60_000);
                i += 2;
            }
            "--samples" if i + 1 < args.len() => {
                samples = args[i + 1].parse().unwrap_or(1).clamp(1, 3600);
                i += 2;
            }
            _ => i += 1,
        }
    }
    (pids, interval_ms, samples)
}

fn main() {
    let (pids, interval_ms, samples) = parse_args();
    if pids.is_empty() {
        eprintln!("picxy-monitor: at least one --pid is required");
        std::process::exit(2);
    }

    let cores = win::logical_cores();
    let mut previous: HashMap<u32, (f64, Instant)> = HashMap::new();

    for pid in &pids {
        if let Some(sample) = win::sample(*pid) {
            previous.insert(*pid, (sample.cpu_ms, Instant::now()));
        }
    }

    for index in 0..samples {
        if index > 0 {
            std::thread::sleep(Duration::from_millis(interval_ms));
        }
        let mut parts = String::new();
        for (n, pid) in pids.iter().enumerate() {
            let Some(sample) = win::sample(*pid) else {
                if n > 0 { parts.push(','); }
                parts.push_str(&format!("{{\"pid\":{},\"alive\":false}}", pid));
                previous.remove(pid);
                continue;
            };
            let now = Instant::now();
            let mut cpu_percent = 0.0f64;
            if let Some((last_cpu, last_time)) = previous.get(pid) {
                let elapsed_ms = now.duration_since(*last_time).as_secs_f64() * 1000.0;
                if elapsed_ms > 1.0 {
                    let delta = (sample.cpu_ms - last_cpu).max(0.0);
                    cpu_percent = (delta / elapsed_ms / cores * 100.0).clamp(0.0, 100.0);
                }
            }
            previous.insert(*pid, (sample.cpu_ms, now));
            if n > 0 { parts.push(','); }
            parts.push_str(&format!(
                "{{\"pid\":{},\"alive\":true,\"cpuPercent\":{:.2},\"workingSetBytes\":{},\"privateCpuMs\":{:.0}}}",
                pid, cpu_percent, sample.working_set, sample.cpu_ms
            ));
        }
        println!("{{\"sample\":{},\"cores\":{},\"processes\":[{}]}}", index, cores as u32, parts);
    }
}
