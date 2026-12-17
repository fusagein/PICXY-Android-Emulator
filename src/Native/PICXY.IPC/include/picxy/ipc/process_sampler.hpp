// PICXY IPC — per-process CPU / memory sampler.
//
// Windows: GetProcessTimes + GetProcessMemoryInfo (kernel32 + psapi).
// Other platforms: returns nothing so callers never invent telemetry.

#pragma once

#include <cstdint>
#include <optional>
#include <unordered_map>

namespace picxy::ipc {

struct ProcessSample {
    std::uint32_t pid = 0;
    bool alive = false;
    double cpu_percent = 0.0;          // share of total host CPU, like Task Manager
    std::uint64_t working_set_bytes = 0;
    std::uint64_t private_bytes = 0;
};

class ProcessSampler {
public:
    /// Samples the process now; the first call for a pid establishes the baseline and
    /// reports 0 % CPU.
    ProcessSample sample(std::uint32_t pid);
    void forget(std::uint32_t pid);
    static unsigned logical_cores();

private:
    struct Baseline {
        double cpu_ms = 0.0;
        std::uint64_t qpc = 0;
    };
    std::unordered_map<std::uint32_t, Baseline> baselines_;
    static std::uint64_t now_qpc();
    static double qpc_frequency();
};

}  // namespace picxy::ipc
