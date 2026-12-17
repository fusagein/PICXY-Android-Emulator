#include "picxy/ipc/process_sampler.hpp"

#include <algorithm>
#include <thread>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX 1
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN 1
#endif
#include <windows.h>
#include <psapi.h>
#endif

namespace picxy::ipc {

#ifdef _WIN32

namespace {
std::uint64_t filetime_to_u64(const FILETIME& ft) {
    return (static_cast<std::uint64_t>(ft.dwHighDateTime) << 32) | ft.dwLowDateTime;
}
}  // namespace

std::uint64_t ProcessSampler::now_qpc() {
    LARGE_INTEGER counter{};
    QueryPerformanceCounter(&counter);
    return static_cast<std::uint64_t>(counter.QuadPart);
}

double ProcessSampler::qpc_frequency() {
    static const double frequency = [] {
        LARGE_INTEGER f{};
        QueryPerformanceFrequency(&f);
        return f.QuadPart > 0 ? static_cast<double>(f.QuadPart) : 1.0;
    }();
    return frequency;
}

unsigned ProcessSampler::logical_cores() {
    const unsigned cores = std::thread::hardware_concurrency();
    return cores == 0 ? 1u : cores;
}

ProcessSample ProcessSampler::sample(std::uint32_t pid) {
    ProcessSample result;
    result.pid = pid;

    const HANDLE handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_VM_READ, FALSE, pid);
    if (handle == nullptr) {
        baselines_.erase(pid);
        return result;
    }

    FILETIME creation{}, exit_time{}, kernel{}, user{};
    const bool times_ok = GetProcessTimes(handle, &creation, &exit_time, &kernel, &user) != 0;

    PROCESS_MEMORY_COUNTERS_EX memory{};
    memory.cb = sizeof(memory);
    const bool memory_ok = GetProcessMemoryInfo(handle, reinterpret_cast<PROCESS_MEMORY_COUNTERS*>(&memory), sizeof(memory)) != 0;

    // 100-ns units -> milliseconds
    const double cpu_ms = times_ok
        ? (static_cast<double>(filetime_to_u64(kernel)) + static_cast<double>(filetime_to_u64(user))) / 10000.0
        : 0.0;

    CloseHandle(handle);

    result.alive = true;
    result.working_set_bytes = memory_ok ? static_cast<std::uint64_t>(memory.WorkingSetSize) : 0;
    result.private_bytes = memory_ok ? static_cast<std::uint64_t>(memory.PrivateUsage) : 0;

    const std::uint64_t now = now_qpc();
    const auto it = baselines_.find(pid);
    if (it != baselines_.end()) {
        const double elapsed_ms = static_cast<double>(now - it->second.qpc) * 1000.0 / qpc_frequency();
        if (elapsed_ms > 1.0) {
            const double delta = std::max(0.0, cpu_ms - it->second.cpu_ms);
            result.cpu_percent = std::clamp(delta / elapsed_ms / static_cast<double>(logical_cores()) * 100.0, 0.0, 100.0);
        }
    }
    baselines_[pid] = Baseline{cpu_ms, now};
    return result;
}

#else  // !_WIN32

std::uint64_t ProcessSampler::now_qpc() { return 0; }
double ProcessSampler::qpc_frequency() { return 1.0; }

unsigned ProcessSampler::logical_cores() {
    const unsigned cores = std::thread::hardware_concurrency();
    return cores == 0 ? 1u : cores;
}

ProcessSample ProcessSampler::sample(std::uint32_t pid) {
    // Without a Windows host there is no supported way to read another process's counters here;
    // reporting "not alive" is honest and keeps the protocol well-formed.
    ProcessSample result;
    result.pid = pid;
    result.alive = false;
    return result;
}

#endif

void ProcessSampler::forget(std::uint32_t pid) { baselines_.erase(pid); }

}  // namespace picxy::ipc
