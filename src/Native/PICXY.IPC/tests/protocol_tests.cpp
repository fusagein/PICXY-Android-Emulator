// Dependency-free unit tests for the PICXY IPC protocol helpers.

#include <cstdio>
#include <cstdlib>
#include <string>
#include <vector>

#include "picxy/ipc/process_sampler.hpp"
#include "picxy/ipc/protocol.hpp"

namespace {

int failures = 0;

void check(bool condition, const char* expression, int line) {
    if (!condition) {
        std::fprintf(stderr, "FAIL line %d: %s\n", line, expression);
        ++failures;
    }
}

#define CHECK(expr) check((expr), #expr, __LINE__)

void test_kind_names() {
    using namespace picxy::ipc;
    CHECK(std::string(to_string(MessageKind::Hello)) == "hello");
    CHECK(std::string(to_string(MessageKind::HelloAck)) == "hello_ack");
    CHECK(std::string(to_string(MessageKind::Subscribe)) == "subscribe");
    CHECK(std::string(to_string(MessageKind::Telemetry)) == "telemetry");
    CHECK(std::string(to_string(MessageKind::Error)) == "error");
    CHECK(std::string(to_string(MessageKind::Shutdown)) == "shutdown");
}

void test_json_escape() {
    using namespace picxy::ipc;
    CHECK(json_escape("plain") == "plain");
    CHECK(json_escape("a\"b") == "a\\\"b");
    CHECK(json_escape("back\\slash") == "back\\\\slash");
    CHECK(json_escape("line\nbreak") == "line\\nbreak");
    CHECK(json_escape(std::string("\x01", 1)) == "\\u0001");
}

void test_json_get_string() {
    using namespace picxy::ipc;
    const std::string payload = R"({"type":"subscribe","client":"PICXY.App","intervalMs":500})";
    std::string value;
    CHECK(json_get_string(payload, "type", value) && value == "subscribe");
    CHECK(json_get_string(payload, "client", value) && value == "PICXY.App");
    CHECK(!json_get_string(payload, "missing", value));
}

void test_json_get_number() {
    using namespace picxy::ipc;
    const std::string payload = R"({"type":"subscribe","intervalMs":1250,"ratio":0.75})";
    double number = 0;
    CHECK(json_get_number(payload, "intervalMs", number) && number == 1250.0);
    CHECK(json_get_number(payload, "ratio", number) && number > 0.74 && number < 0.76);
    CHECK(!json_get_number(payload, "absent", number));
}

void test_frame_splitting() {
    using namespace picxy::ipc;
    std::string carry;
    auto frames = split_frames(carry, "{\"a\":1}\n{\"b\":2}\n{\"c\"");
    CHECK(frames.size() == 2);
    CHECK(frames[0] == "{\"a\":1}");
    CHECK(frames[1] == "{\"b\":2}");
    CHECK(carry == "{\"c\"");

    frames = split_frames(carry, ":3}\r\n");
    CHECK(frames.size() == 1);
    CHECK(frames[0] == "{\"c\":3}");
    CHECK(carry.empty());
}

void test_oversized_carry_is_dropped() {
    using namespace picxy::ipc;
    std::string carry(kMaxMessageBytes + 10, 'x');
    auto frames = split_frames(carry, "more");
    CHECK(frames.empty());
    CHECK(carry.empty());
}

void test_sampler_reports_missing_process() {
    using namespace picxy::ipc;
    ProcessSampler sampler;
    // PID 0x7FFFFFFF is not a valid process; the sampler must report it as not alive
    // instead of fabricating numbers.
    const auto sample = sampler.sample(0x7FFFFFFFu);
    CHECK(!sample.alive);
    CHECK(sample.cpu_percent == 0.0);
    CHECK(sample.working_set_bytes == 0);
    CHECK(ProcessSampler::logical_cores() >= 1);
}

}  // namespace

int main() {
    test_kind_names();
    test_json_escape();
    test_json_get_string();
    test_json_get_number();
    test_frame_splitting();
    test_oversized_carry_is_dropped();
    test_sampler_reports_missing_process();

    if (failures == 0) {
        std::printf("picxy_ipc_tests: all checks passed\n");
        return 0;
    }
    std::fprintf(stderr, "picxy_ipc_tests: %d check(s) failed\n", failures);
    return 1;
}
