cmake_minimum_required(VERSION 3.24)

project(PICXY.Android.Emulator
    VERSION 0.1.0
    DESCRIPTION "PICXY Android Emulator — native components"
    LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

if(NOT CMAKE_BUILD_TYPE AND NOT CMAKE_CONFIGURATION_TYPES)
    set(CMAKE_BUILD_TYPE Release CACHE STRING "" FORCE)
endif()

# Keep every executable in one predictable place: build/native/<config>/picxy-* regardless of
# generator. CI and the PowerShell build scripts depend on this layout.
set(CMAKE_RUNTIME_OUTPUT_DIRECTORY ${CMAKE_BINARY_DIR})
set(CMAKE_RUNTIME_OUTPUT_DIRECTORY_DEBUG ${CMAKE_BINARY_DIR})
set(CMAKE_RUNTIME_OUTPUT_DIRECTORY_RELEASE ${CMAKE_BINARY_DIR})

enable_testing()

add_subdirectory(src/Native/PICXY.IPC)

# The tiny Win32 launcher (PICXY.exe) is Windows-only: it starts the WinUI 3 desktop app.
if(WIN32)
    add_subdirectory(src/Native/PICXY.Launcher)
endif()

message(STATUS "PICXY native build configured (${CMAKE_SYSTEM_NAME}, ${CMAKE_CXX_COMPILER_ID} ${CMAKE_CXX_COMPILER_VERSION})")
