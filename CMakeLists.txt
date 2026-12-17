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

enable_testing()

add_subdirectory(src/Native/PICXY.IPC)

message(STATUS "PICXY native build configured (${CMAKE_SYSTEM_NAME}, ${CMAKE_CXX_COMPILER_ID} ${CMAKE_CXX_COMPILER_VERSION})")
