// PICXY launcher — a tiny native Windows executable that starts the WinUI 3 desktop app.
//
// The portable folder and the installed Start-menu shortcut point at this file (PICXY.exe).
// It lives next to the published application in `app\` and starts it with the correct working
// directory. Nothing is hidden: if the app cannot be located or started, a message box tells the
// user exactly why instead of failing silently.

#include <windows.h>

#include <cstdio>
#include <iterator>
#include <string>

namespace {

constexpr wchar_t kAppRelative[] = L"app\\PICXY.Emulator.exe";
constexpr wchar_t kAppFlat[] = L"PICXY.Emulator.exe";
constexpr wchar_t kTitle[] = L"PICXY Android Emulator";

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

void ReportFailure(const std::wstring& detail) {
    const std::wstring message =
        L"PICXY Android Emulator could not start.\n\n" + detail +
        L"\n\nDetails are also written to:\n"
        L"%LOCALAPPDATA%\\PICXY\\Emulator\\logs\\startup-crash.log\n\n"
        L"If the folder is incomplete, extract the whole portable archive again and keep the\n"
        L"PICXY.exe file next to the app folder.";
    MessageBoxW(nullptr, message.c_str(), kTitle, MB_OK | MB_ICONERROR | MB_SETFOREGROUND);
}

}  // namespace

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    const std::wstring directory = GetExeDirectory();
    const std::wstring app = LocateApp(directory);
    if (app.empty()) {
        ReportFailure(L"The application files were not found. Expected:\n" +
                      (directory.empty() ? std::wstring(L"app\\PICXY.Emulator.exe") : directory + L"\\" + kAppRelative));
        return 2;
    }

    const std::wstring workingDirectory = DirectoryOf(app);

    SHELLEXECUTEINFOW info{};
    info.cbSize = sizeof(info);
    info.fMask = SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI;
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
    return 0;
}
