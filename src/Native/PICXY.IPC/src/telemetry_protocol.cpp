#include "picxy/ipc/protocol.hpp"

#include <cstdio>
#include <string>

#include "picxy/ipc/process_sampler.hpp"

namespace picxy::ipc {

/// Builds the JSON payload for one telemetry sample.
std::string format_telemetry(const ProcessSample& sample, std::uint64_t timestamp_unix_ms) {
    char buffer[512];
    std::snprintf(buffer, sizeof(buffer),
                  "{\"type\":\"%s\",\"pid\":%u,\"alive\":%s,\"cpuPercent\":%.2f,"
                  "\"workingSetBytes\":%llu,\"privateBytes\":%llu,\"timestampUnixMs\":%llu}",
                  to_string(MessageKind::Telemetry),
                  sample.pid,
                  sample.alive ? "true" : "false",
                  sample.cpu_percent,
                  static_cast<unsigned long long>(sample.working_set_bytes),
                  static_cast<unsigned long long>(sample.private_bytes),
                  static_cast<unsigned long long>(timestamp_unix_ms));
    return std::string(buffer);
}

}  // namespace picxy::ipc
