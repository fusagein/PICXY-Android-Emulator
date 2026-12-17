@echo off
rem ─────────────────────────────────────────────────────────────────────────────
rem  PICXY Android Emulator — one-shot build wrapper for cmd.exe / CI
rem  Requires: Rust toolchain, CMake, .NET 10 SDK, Visual Studio 2022 C++ tools
rem ─────────────────────────────────────────────────────────────────────────────
setlocal

set CONFIG=%1
if "%CONFIG%"=="" set CONFIG=Release

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-all.ps1" -Configuration %CONFIG%
if errorlevel 1 (
    echo.
    echo PICXY build FAILED with exit code %errorlevel%.
    exit /b %errorlevel%
)

echo.
echo PICXY build completed successfully.
exit /b 0
