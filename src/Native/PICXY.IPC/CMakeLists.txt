cmake_minimum_required(VERSION 3.24)
project(PICXY.IPC VERSION 0.1.0 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_library(picxy_ipc STATIC
    src/process_sampler.cpp
    include/picxy/ipc/process_sampler.hpp
    include/picxy/ipc/protocol.hpp
)
target_include_directories(picxy_ipc PUBLIC include)
if(MSVC)
    target_compile_options(picxy_ipc PRIVATE /W4 /permissive- /utf-8)
else()
    target_compile_options(picxy_ipc PRIVATE -Wall -Wextra -Wpedantic)
endif()

if(WIN32)
    target_link_libraries(picxy_ipc PUBLIC psapi)
else()
    find_package(Threads REQUIRED)
    target_link_libraries(picxy_ipc PUBLIC Threads::Threads)
endif()

add_executable(picxy-telemetry src/telemetry_server.cpp)
target_link_libraries(picxy-telemetry PRIVATE picxy_ipc)
if(MSVC)
    target_compile_options(picxy-telemetry PRIVATE /W4 /permissive- /utf-8)
else()
    target_compile_options(picxy-telemetry PRIVATE -Wall -Wextra -Wpedantic)
endif()

if(MSVC)
    # NOMINMAX: windows.h defines min/max macros that break std::min / std::max.
    target_compile_definitions(picxy_ipc PUBLIC _CRT_SECURE_NO_WARNINGS NOMINMAX WIN32_LEAN_AND_MEAN)
    target_compile_definitions(picxy-telemetry PRIVATE NOMINMAX WIN32_LEAN_AND_MEAN)
endif()

# ── Unit tests ────────────────────────────────────────────────────────────────
include(CTest)
if(BUILD_TESTING)
    add_executable(picxy_ipc_tests tests/protocol_tests.cpp)
    target_link_libraries(picxy_ipc_tests PRIVATE picxy_ipc)
    add_test(NAME picxy_ipc_tests COMMAND picxy_ipc_tests)
endif()
