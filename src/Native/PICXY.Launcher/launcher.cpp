// PICXY launcher — a tiny native Windows executable that starts the WinUI 3 desktop app.
//
// The portable folder and the installed Start-menu shortcut point at this file (PICXY.exe).
// It lives next to the published application in `app\` and starts it with the correct working
// directory.
//
// Beyond starting the app, the launcher is the user's safety net: a WinUI 3 failure can be a
// *native* crash (e.g. 0xC000027B stowed exception) that no managed catch block can report.
// So after starting the app the launcher watches it for a few seconds; if it dies immediately,
// the launcher shows a message box with the exit code and where to look, instead of the user
// seeing nothing happen.

#include <windows.h>

#include <cstdio>
#include <iterator>
#include <string>

namespace {

constexpr wchar_t kAppRelative[] = L"app\\PICXY.Emulator.exe";
constexpr wchar_t kAppFlat[] = L"PICXY.Emulator.exe";
constexpr wchar_t kTitle[] = L"PICXY Android Emulator";
constexpr DWORD kWatchMilliseconds = 6000;

std::wstring GetExeDirectory() {
    wchar_t buffer[MAX_PATH * 4];
    constexpr DWORD kCapacity = static_cast<DWORD>(std::size(buffer));
    const DWORD length = GetModuleFileNameW(nullptr, buffer, kCapacity);
    if (length == 0 || length >= kCapacity) {
        return {};
    }
    std::wstring path(buffer, length);
    const size_t slash = path.find_last_of(L"\\/");
    return slash == std::wstring::npos ? std::wstring{} : path.substr(0, slash);
}

// Returns an existing candidate for the desktop executable, or an empty string.
std::wstring LocateApp(const std::wstring& directory) {
    if (directory.empty()) {
        return {};
    }
    const std::wstring nested = directory + L"\\" + kAppRelative;
    if (GetFileAttributesW(nested.c_str()) != INVALID_FILE_ATTRIBUTES) {
        return nested;
    }
    const std::wstring flat = directory + L"\\" + kAppFlat;
    if (GetFileAttributesW(flat.c_str()) != INVALID_FILE_ATTRIBUTES) {
        return flat;
    }
    return {};
}

std::wstring DirectoryOf(const std::wstring& file) {
    const size_t slash = file.find_last_of(L"\\/");
    return slash == std::wstring::npos ? std::wstring{} : file.substr(0, slash);
}

std::wstring FormatExitCode(DWORD code) {
    wchar_t buffer[64];
    swprintf_s(buffer, L"0x%08lX (%lu)", code, code);
    return buffer;
}

void ReportFailure(const std::wstring& detail) {
    const std::wstring message =
        L"PICXY Android Emulator could not start.\n\n" + detail +
        L"\n\nDetails are also written to:\n"
        L"%LOCALAPPDATA%\\PICXY\\Emulator\\logs\\startup-crash.log\n\n"
        L"If the folder is incomplete, extract the whole portable archive again and keep the\n"
        L"PICXY.exe file next to the app folder.";
    MessageBoxW(nullptr, message.c_str(), kTitle, MB_OK | MB_ICONERROR | MB_SETFOREGROUND);
}

// The app exited almost immediately: turn that into something the user can read and act on.
void ReportEarlyExit(DWORD exitCode) {
    std::wstring hint;
    if (exitCode == 0xC000027Bu || exitCode == 0xC0000135u || exitCode == 0xC0000142u ||
        exitCode == 0xC000007Bu) {
        hint =
            L"\nThe engine failed to load its own resources or runtime files. The usual cause is a\n"
            L"missing or incomplete app folder - extract the portable archive again (keep\n"
            L"PICXY.exe next to the app folder) and do not run PICXY.exe from inside the zip.\n"
            L"\nIf it still fails, install the Microsoft Visual C++ 2015-2022 (x64) runtime from\n"
            L"https://aka.ms/vs/17/release/vc_redist.x64.exe and try again.";
    } else {
        hint =
            L"\nIf this keeps happening, restart Windows and try again - another copy may still be\n"
            L"running. The startup log below has the details.";
    }

    const std::wstring message =
        L"PICXY Android Emulator closed immediately after starting.\n\nExit code: " +
        FormatExitCode(exitCode) + L"\n\nLog file:\n"
        L"%LOCALAPPDATA%\\PICXY\\Emulator\\logs\\startup-crash.log" + hint;
    MessageBoxW(nullptr, message.c_str(), kTitle, MB_OK | MB_ICONERROR | MB_SETFOREGROUND);
}

}  // namespace

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    const std::wstring directory = GetExeDirectory();
    const std::wstring app = LocateApp(directory);
    if (app.empty()) {
        ReportFailure(L"The application files were not found. Expected:\n" +
                      (directory.empty() ? std::wstring(L"app\\PICXY.Emulator.exe")
                                         : directory + L"\\" + kAppRelative));
        return 2;
    }

    const std::wstring workingDirectory = DirectoryOf(app);

    SHELLEXECUTEINFOW info{};
    info.cbSize = sizeof(info);
    info.fMask = SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI | SEE_MASK_NOCLOSEPROCESS;
    info.lpVerb = L"open";
    info.lpFile = app.c_str();
    info.lpDirectory = workingDirectory.c_str();
    info.nShow = SW_SHOWNORMAL;

    if (!ShellExecuteExW(&info)) {
        const DWORD error = GetLastError();
        wchar_t buffer[512];
        swprintf_s(buffer, L"Starting %s failed (Windows error %lu).", app.c_str(), error);
        ReportFailure(buffer);
        return 1;
    }

    // Watch the app briefly. A healthy app keeps running; a broken one dies in milliseconds.
    if (info.hProcess != nullptr) {
        const DWORD waitResult = WaitForSingleObject(info.hProcess, kWatchMilliseconds);
        if (waitResult == WAIT_OBJECT_0) {
            DWORD exitCode = 0;
            if (GetExitCodeProcess(info.hProcess, &exitCode)) {
                // 0 would mean a clean, deliberate exit - nothing to report.
                if (exitCode != 0) {
                    ReportEarlyExit(exitCode);
                }
            }
        }
        CloseHandle(info.hProcess);
    }

    return 0;
}
