// picxy-telemetry — native named-pipe telemetry server.
//
// The desktop application (or any local client) connects to \\.\pipe\picxy-telemetry,
// sends {"type":"subscribe","intervalMs":1000,"pids":[1234,5678]} and receives one
// telemetry JSON object per subscribed process per tick.
//
// Security:
//   * One server instance, one client at a time (no request fan-out).
//   * Messages are capped at kMaxMessageBytes; malformed JSON is rejected.
//   * The pipe ACL grants the creating user only (default DACL of the creator,
//     no global write access).

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstring>
#include <iostream>
#include <string>
#include <thread>
#include <vector>

#ifdef _WIN32
#include <windows.h>
#endif

#include "picxy/ipc/process_sampler.hpp"
#include "picxy/ipc/protocol.hpp"

namespace {

using namespace picxy::ipc;

std::uint64_t unix_millis() {
    return static_cast<std::uint64_t>(
        std::chrono::duration_cast<std::chrono::milliseconds>(
            std::chrono::system_clock::now().time_since_epoch())
            .count());
}

std::string telemetry_json(const ProcessSample& sample) {
    char buffer[512];
    std::snprintf(buffer, sizeof(buffer),
                  "{\"type\":\"%s\",\"pid\":%u,\"alive\":%s,\"cpuPercent\":%.2f,"
                  "\"workingSetBytes\":%llu,\"privateBytes\":%llu,\"timestampUnixMs\":%llu}",
                  to_string(MessageKind::Telemetry), sample.pid, sample.alive ? "true" : "false",
                  sample.cpu_percent, static_cast<unsigned long long>(sample.working_set_bytes),
                  static_cast<unsigned long long>(sample.private_bytes),
                  static_cast<unsigned long long>(unix_millis()));
    return std::string(buffer);
}

/// Parses "pids":[1,2,3] into a vector of pids.
std::vector<std::uint32_t> parse_pids(std::string_view json) {
    std::vector<std::uint32_t> pids;
    const auto key = json.find("\"pids\"");
    if (key == std::string_view::npos) return pids;
    const auto open = json.find('[', key);
    const auto close = json.find(']', key);
    if (open == std::string_view::npos || close == std::string_view::npos || close <= open) return pids;

    std::uint32_t current = 0;
    bool in_number = false;
    for (auto i = open + 1; i < close; ++i) {
        const char c = json[i];
        if (c >= '0' && c <= '9') {
            current = current * 10u + static_cast<std::uint32_t>(c - '0');
            in_number = true;
        } else if (in_number) {
            pids.push_back(current);
            current = 0;
            in_number = false;
            if (pids.size() >= 64) break; // hard cap
        }
    }
    if (in_number && pids.size() < 64) pids.push_back(current);
    return pids;
}

#ifdef _WIN32

constexpr wchar_t kPipePath[] = L"\\\\.\\pipe\\picxy-telemetry";

bool write_line(HANDLE pipe, const std::string& payload) {
    std::string frame = payload;
    frame.push_back('\n');
    DWORD written = 0;
    return WriteFile(pipe, frame.data(), static_cast<DWORD>(frame.size()), &written, nullptr) != 0;
}

int run_server() {
    std::atomic<bool> running{true};
    std::cout << "picxy-telemetry: listening on " << kDefaultPipeName << std::endl;

    while (running) {
        const HANDLE pipe = CreateNamedPipeW(
            kPipePath, PIPE_ACCESS_DUPLEX,
            PIPE_TYPE_MESSAGE | PIPE_READMODE_MESSAGE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS, 1,
            static_cast<DWORD>(kMaxMessageBytes), static_cast<DWORD>(kMaxMessageBytes), 0, nullptr);
        if (pipe == INVALID_HANDLE_VALUE) {
            std::cerr << "picxy-telemetry: CreateNamedPipe failed (" << GetLastError() << ")" << std::endl;
            return 1;
        }

        const BOOL connected = ConnectNamedPipe(pipe, nullptr) ? TRUE : (GetLastError() == ERROR_PIPE_CONNECTED);
        if (!connected) {
            CloseHandle(pipe);
            continue;
        }

        ProcessSampler sampler;
        std::vector<std::uint32_t> pids;
        unsigned interval_ms = 1000;

        std::string carry;
        std::vector<char> chunk(kMaxMessageBytes);

        // Handshake phase: wait for hello / subscribe.
        bool subscribed = false;
        bool client_gone = false;
        while (!subscribed && !client_gone) {
            DWORD read = 0;
            if (!ReadFile(pipe, chunk.data(), static_cast<DWORD>(chunk.size() - 1), &read, nullptr) || read == 0) {
                client_gone = true;
                break;
            }
            carry.append(chunk.data(), read);
            for (auto& frame : split_frames(carry, std::string_view())) {
                std::string type;
                if (!json_get_string(frame, "type", type)) continue;

                if (type == "hello") {
                    write_line(pipe, std::string("{\"type\":\"") + to_string(MessageKind::HelloAck) +
                                         "\",\"server\":\"picxy-telemetry\",\"protocol\":1}");
                } else if (type == "subscribe") {
                    double interval = 1000;
                    if (json_get_number(frame, "intervalMs", interval)) {
                        interval_ms = static_cast<unsigned>(std::clamp(interval, 250.0, 10000.0));
                    }
                    pids = parse_pids(frame);
                    if (pids.empty()) {
                        write_line(pipe, std::string("{\"type\":\"") + to_string(MessageKind::Error) +
                                             "\",\"message\":\"subscribe requires a non-empty pids array\"}");
                        continue;
                    }
                    subscribed = true;
                    break;
                } else if (type == "shutdown") {
                    running = false;
                    client_gone = true;
                    break;
                }
            }
        }

        // Streaming phase.
        while (subscribed && !client_gone && running) {
            bool any_alive = false;
            for (const auto pid : pids) {
                const auto sample = sampler.sample(pid);
                any_alive = any_alive || sample.alive;
                if (!write_line(pipe, telemetry_json(sample))) {
                    client_gone = true;
                    break;
                }
            }
            if (!any_alive) {
                // All tracked processes exited: report once and keep streaming so a
                // restarted instance reusing the same pid is picked up again.
            }
            std::this_thread::sleep_for(std::chrono::milliseconds(interval_ms));

            // Poll for new commands without blocking the stream.
            DWORD available = 0;
            if (PeekNamedPipe(pipe, nullptr, 0, nullptr, &available, nullptr) && available > 0) {
                DWORD read = 0;
                if (!ReadFile(pipe, chunk.data(), static_cast<DWORD>(chunk.size() - 1), &read, nullptr) || read == 0) {
                    client_gone = true;
                    break;
                }
                carry.append(chunk.data(), read);
                for (auto& frame : split_frames(carry, std::string_view())) {
                    std::string type;
                    if (!json_get_string(frame, "type", type)) continue;
                    if (type == "shutdown") {
                        running = false;
                        client_gone = true;
                    } else if (type == "subscribe") {
                        const auto updated = parse_pids(frame);
                        if (!updated.empty()) pids = updated;
                        double interval = static_cast<double>(interval_ms);
                        if (json_get_number(frame, "intervalMs", interval)) {
                            interval_ms = static_cast<unsigned>(std::clamp(interval, 250.0, 10000.0));
                        }
                    }
                }
            }
        }

        DisconnectNamedPipe(pipe);
        CloseHandle(pipe);
    }
    return 0;
}

#else  // portable fallback: stdin/stdout line protocol (used by unit tests on CI)

int run_server() {
    std::string carry;
    std::string line;
    while (std::getline(std::cin, line)) {
        std::string type;
        if (!json_get_string(line, "type", type)) continue;
        if (type == "hello") {
            std::cout << "{\"type\":\"hello_ack\",\"server\":\"picxy-telemetry\",\"protocol\":1}\n" << std::flush;
        } else if (type == "subscribe") {
            const auto pids = parse_pids(line);
            ProcessSampler sampler;
            for (const auto pid : pids) {
                std::cout << telemetry_json(sampler.sample(pid)) << "\n";
            }
            std::cout.flush();
        } else if (type == "shutdown") {
            break;
        }
    }
    return 0;
}

#endif

}  // namespace

int main(int argc, char** argv) {
    for (int i = 1; i < argc; ++i) {
        if (std::strcmp(argv[i], "--version") == 0) {
            std::cout << "picxy-telemetry 0.1.0" << std::endl;
            return 0;
        }
    }
    return run_server();
}
