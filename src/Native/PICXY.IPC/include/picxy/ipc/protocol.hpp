// PICXY IPC — wire protocol shared by the native telemetry server and its clients.
//
// Transport: Windows named pipe in message mode (\\.\pipe\picxy-telemetry).
// Framing:   newline-delimited JSON objects (UTF-8), one object per message.
//            A message is capped at kMaxMessageBytes to keep a hostile client
//            from forcing unbounded allocations.
//
// This header is platform-neutral so it can be unit tested on any toolchain.

#pragma once

#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace picxy::ipc {

inline constexpr const char* kDefaultPipeName = "picxy-telemetry";
inline constexpr std::size_t kMaxMessageBytes = 64 * 1024;

enum class MessageKind : std::uint8_t {
    Hello = 0,       // client -> server: {"type":"hello","client":"PICXY.App","protocol":1}
    HelloAck,        // server -> client
    Subscribe,       // client -> server: {"type":"subscribe","intervalMs":1000,"pids":[1234]}
    Telemetry,       // server -> client: one sample per subscribed process
    Error,           // server -> client
    Shutdown         // client -> server
};

inline const char* to_string(MessageKind kind) {
    switch (kind) {
        case MessageKind::Hello: return "hello";
        case MessageKind::HelloAck: return "hello_ack";
        case MessageKind::Subscribe: return "subscribe";
        case MessageKind::Telemetry: return "telemetry";
        case MessageKind::Error: return "error";
        case MessageKind::Shutdown: return "shutdown";
    }
    return "unknown";
}

/// Escapes a string for embedding in a JSON string literal (no allocation of quotes).
inline std::string json_escape(std::string_view input) {
    std::string out;
    out.reserve(input.size() + 8);
    for (const unsigned char ch : input) {
        switch (ch) {
            case '"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (ch < 0x20) {
                    static constexpr char kHex[] = "0123456789abcdef";
                    out += "\\u00";
                    out += kHex[(ch >> 4) & 0xF];
                    out += kHex[ch & 0xF];
                } else {
                    out += static_cast<char>(ch);
                }
        }
    }
    return out;
}

/// Extracts a string field from a flat JSON object. Returns false when absent.
/// The parser is intentionally minimal: it handles the flat objects this protocol uses
/// and never attempts to interpret nested structures.
inline bool json_get_string(std::string_view json, std::string_view key, std::string& value) {
    const std::string needle = "\"" + std::string(key) + "\"";
    auto pos = json.find(needle);
    if (pos == std::string_view::npos) return false;
    pos = json.find(':', pos + needle.size());
    if (pos == std::string_view::npos) return false;
    pos = json.find('"', pos);
    if (pos == std::string_view::npos) return false;
    auto end = json.find('"', pos + 1);
    if (end == std::string_view::npos) return false;
    value.assign(json.substr(pos + 1, end - pos - 1));
    return true;
}

/// Extracts a numeric field from a flat JSON object. Returns false when absent or malformed.
inline bool json_get_number(std::string_view json, std::string_view key, double& value) {
    const std::string needle = "\"" + std::string(key) + "\"";
    auto pos = json.find(needle);
    if (pos == std::string_view::npos) return false;
    pos = json.find(':', pos + needle.size());
    if (pos == std::string_view::npos) return false;
    ++pos;
    while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t')) ++pos;

    std::size_t consumed = 0;
    std::string token;
    while (pos + consumed < json.size()) {
        const char c = json[pos + consumed];
        if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') {
            token += c;
            ++consumed;
        } else {
            break;
        }
    }
    if (token.empty()) return false;
    try {
        value = std::stod(token);
    } catch (...) {
        return false;
    }
    return true;
}

/// Splits a byte stream into complete newline-delimited frames.
/// Partial trailing data stays in `carry` for the next call.
inline std::vector<std::string> split_frames(std::string& carry, std::string_view chunk) {
    carry.append(chunk.data(), chunk.size());
    std::vector<std::string> frames;
    std::size_t start = 0;
    while (true) {
        const auto newline = carry.find('\n', start);
        if (newline == std::string::npos) break;
        auto frame = carry.substr(start, newline - start);
        if (!frame.empty() && frame.back() == '\r') frame.pop_back();
        if (!frame.empty()) frames.push_back(std::move(frame));
        start = newline + 1;
    }
    carry.erase(0, start);
    if (carry.size() > kMaxMessageBytes) carry.clear(); // drop oversized garbage
    return frames;
}

}  // namespace picxy::ipc
