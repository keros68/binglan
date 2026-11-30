#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <sddl.h>
#include <cstdint>
#include <cwchar>
#include <cwctype>
#include <string>
#include <vector>

namespace {

constexpr uint32_t kProtocolMagic = 0x424C4548u; // 'BLEH'
constexpr uint32_t kProtocolVersion = 1u;

constexpr uint32_t kCmdPing = 1u;
constexpr uint32_t kCmdRestoreAndFocus = 2u;
constexpr uint32_t kCmdMinimize = 3u;
constexpr uint32_t kCmdShutdown = 4u;

constexpr DWORD kPipeBufferSize = 1024;
constexpr DWORD kReadWriteTimeoutMs = 2000;
constexpr int kRestorePollCount = 8;
constexpr DWORD kRestorePollDelayMs = 40;
constexpr int kMinimizePollCount = 4;
constexpr DWORD kMinimizePollDelayMs = 30;

#pragma pack(push, 1)
struct HelperRequest {
    uint32_t magic;
    uint32_t version;
    uint32_t command;
    uint32_t expectedPid;
    uint64_t hwnd;
};

struct HelperResponse {
    uint32_t magic;
    uint32_t version;
    uint32_t succeeded;
    uint32_t win32Error;
    uint32_t isMinimizedAfter;
    uint32_t isElevatedHelper;
    uint64_t foregroundAfter;
};
#pragma pack(pop)

static_assert(sizeof(HelperRequest) == 24, "HelperRequest size mismatch");
static_assert(sizeof(HelperResponse) == 32, "HelperResponse size mismatch");

struct HandleGuard {
    HANDLE handle = nullptr;
    HandleGuard() = default;
    explicit HandleGuard(HANDLE h) : handle(h) {}
    ~HandleGuard() {
        if (handle && handle != INVALID_HANDLE_VALUE) {
            CloseHandle(handle);
        }
    }
    HandleGuard(const HandleGuard&) = delete;
    HandleGuard& operator=(const HandleGuard&) = delete;
    bool valid() const { return handle && handle != INVALID_HANDLE_VALUE; }
};

bool IsCurrentProcessElevated() {
    HANDLE rawToken = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &rawToken)) {
        return false;
    }
    HandleGuard token(rawToken);
    TOKEN_ELEVATION elevation{};
    DWORD length = 0;
    if (!GetTokenInformation(token.handle, TokenElevation, &elevation, sizeof(elevation), &length)) {
        return false;
    }
    return elevation.TokenIsElevated != 0;
}

bool QueryProcessUserSidString(HANDLE processHandle, std::wstring& outSid) {
    HANDLE rawToken = nullptr;
    if (!OpenProcessToken(processHandle, TOKEN_QUERY, &rawToken)) {
        return false;
    }
    HandleGuard token(rawToken);

    DWORD required = 0;
    GetTokenInformation(token.handle, TokenUser, nullptr, 0, &required);
    if (required == 0) {
        return false;
    }

    std::vector<BYTE> buffer(required);
    if (!GetTokenInformation(token.handle, TokenUser, buffer.data(), required, &required)) {
        return false;
    }

    const auto* user = reinterpret_cast<const TOKEN_USER*>(buffer.data());
    LPWSTR sidText = nullptr;
    if (!ConvertSidToStringSidW(user->User.Sid, &sidText)) {
        return false;
    }
    outSid.assign(sidText);
    LocalFree(sidText);
    return !outSid.empty();
}

void CancelAndDrainOverlapped(HANDLE pipe, OVERLAPPED& ov) {
    CancelIoEx(pipe, &ov);
    DWORD ignored = 0;
    GetOverlappedResult(pipe, &ov, &ignored, TRUE);
}

bool IsSafePipeName(const std::wstring& name) {
    const std::wstring prefix = L"BingLan.ElevatedWindowHelper.";
    if (name.size() <= prefix.size() || name.size() > 128) {
        return false;
    }
    if (name.compare(0, prefix.size(), prefix) != 0) {
        return false;
    }
    for (wchar_t ch : name) {
        const bool ok = (ch >= L'0' && ch <= L'9')
            || (ch >= L'a' && ch <= L'z')
            || (ch >= L'A' && ch <= L'Z')
            || ch == L'.' || ch == L'_' || ch == L'-';
        if (!ok) {
            return false;
        }
    }
    return true;
}

bool ParseCommandLine(DWORD& outParentPid, std::wstring& outPipeName) {
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (!argv) {
        return false;
    }

    bool hasPid = false;
    bool hasPipe = false;
    for (int i = 1; i < argc; ++i) {
        if (wcscmp(argv[i], L"--parent-pid") == 0 && i + 1 < argc) {
            wchar_t* end = nullptr;
            unsigned long parsed = wcstoul(argv[++i], &end, 10);
            if (end && *end == L'\0' && parsed > 0 && parsed <= 0xFFFFFFFFul) {
                outParentPid = static_cast<DWORD>(parsed);
                hasPid = true;
            }
        } else if (wcscmp(argv[i], L"--pipe") == 0 && i + 1 < argc) {
            outPipeName.assign(argv[++i]);
            hasPipe = IsSafePipeName(outPipeName);
        }
    }
    LocalFree(argv);
    return hasPid && hasPipe;
}

bool IsWindowOrOwnedPopup(HWND owner, HWND candidate) {
    for (int depth = 0; depth < 8 && candidate != nullptr; ++depth) {
        if (candidate == owner) {
            return true;
        }
        candidate = GetWindow(candidate, GW_OWNER);
    }
    return false;
}

bool IsVisibleEnabledPopup(HWND root, HWND popup) {
    return popup != nullptr
        && popup != root
        && IsWindow(popup)
        && IsWindowVisible(popup)
        && IsWindowEnabled(popup)
        && IsWindowOrOwnedPopup(root, popup);
}

HWND ResolvePopupOrSelf(HWND window) {
    HWND current = window;
    for (int depth = 0; depth < 8 && current != nullptr; ++depth) {
        HWND popup = GetLastActivePopup(current);
        if (popup == nullptr || popup == current) {
            break;
        }
        if (IsVisibleEnabledPopup(window, popup)) {
            return popup;
        }
        current = popup;
    }
    if (!IsWindowEnabled(window)) {
        HWND enabledPopup = GetWindow(window, GW_ENABLEDPOPUP);
        if (IsVisibleEnabledPopup(window, enabledPopup)) {
            return enabledPopup;
        }
    }
    return window;
}

HelperResponse MakeResponse(uint32_t succeeded, uint32_t win32Error, uint32_t isMinimized, bool elevated, HWND fg) {
    HelperResponse resp{};
    resp.magic = kProtocolMagic;
    resp.version = kProtocolVersion;
    resp.succeeded = succeeded;
    resp.win32Error = win32Error;
    resp.isMinimizedAfter = isMinimized;
    resp.isElevatedHelper = elevated ? 1u : 0u;
    resp.foregroundAfter = static_cast<uint64_t>(reinterpret_cast<uintptr_t>(fg));
    return resp;
}

HelperResponse HandleRequest(
    const HelperRequest& req,
    DWORD parentPid,
    DWORD selfPid,
    DWORD selfSessionId,
    bool elevated,
    bool& shouldShutdown) {

    if (req.magic != kProtocolMagic || req.version != kProtocolVersion) {
        return MakeResponse(0, ERROR_INVALID_DATA, 0, elevated, nullptr);
    }

    if (req.command == kCmdPing) {
        return MakeResponse(1, ERROR_SUCCESS, 0, elevated, nullptr);
    }

    if (req.command == kCmdShutdown) {
        shouldShutdown = true;
        return MakeResponse(1, ERROR_SUCCESS, 0, elevated, nullptr);
    }

    if (req.command != kCmdRestoreAndFocus && req.command != kCmdMinimize) {
        return MakeResponse(0, ERROR_INVALID_FUNCTION, 0, elevated, nullptr);
    }

    HWND hwnd = reinterpret_cast<HWND>(static_cast<uintptr_t>(req.hwnd));
    if (hwnd == nullptr || !IsWindow(hwnd)) {
        return MakeResponse(0, ERROR_INVALID_WINDOW_HANDLE, 0, elevated, nullptr);
    }

    if (GetAncestor(hwnd, GA_ROOT) != hwnd) {
        return MakeResponse(0, ERROR_INVALID_PARAMETER, 0, elevated, nullptr);
    }

    DWORD actualPid = 0;
    GetWindowThreadProcessId(hwnd, &actualPid);
    if (actualPid == 0 || actualPid != req.expectedPid || actualPid == selfPid || actualPid == parentPid) {
        return MakeResponse(0, ERROR_ACCESS_DENIED, IsIconic(hwnd) ? 1u : 0u, elevated, GetForegroundWindow());
    }

    DWORD targetSessionId = 0;
    if (!ProcessIdToSessionId(actualPid, &targetSessionId) || targetSessionId != selfSessionId) {
        return MakeResponse(0, ERROR_ACCESS_DENIED, IsIconic(hwnd) ? 1u : 0u, elevated, GetForegroundWindow());
    }

    if (req.command == kCmdMinimize) {
        BOOL ok = ShowWindowAsync(hwnd, SW_MINIMIZE);
        DWORD err = ok ? ERROR_SUCCESS : GetLastError();
        if (!ok) {
            return MakeResponse(0, err, IsIconic(hwnd) ? 1u : 0u, elevated, GetForegroundWindow());
        }
        for (int i = 0; i < kMinimizePollCount; ++i) {
            if (!IsWindow(hwnd) || IsIconic(hwnd)) {
                break;
            }
            Sleep(kMinimizePollDelayMs);
        }
        const bool minimized = IsWindow(hwnd) && IsIconic(hwnd);
        return MakeResponse(minimized ? 1u : 0u, minimized ? ERROR_SUCCESS : err, minimized ? 1u : 0u, elevated, GetForegroundWindow());
    }

    // kCmdRestoreAndFocus
    DWORD lastError = ERROR_SUCCESS;
    if (IsIconic(hwnd)) {
        if (!ShowWindowAsync(hwnd, SW_RESTORE)) {
            lastError = GetLastError();
        }
    }

    HWND target = ResolvePopupOrSelf(hwnd);
    if (!SetForegroundWindow(target)) {
        const DWORD fgErr = GetLastError();
        if (lastError == ERROR_SUCCESS) {
            lastError = fgErr;
        }
    }

    bool activated = false;
    bool stillMinimized = IsIconic(hwnd) != FALSE;
    HWND currentFg = GetForegroundWindow();
    bool retriedAfterRestore = false;

    for (int i = 0; i < kRestorePollCount; ++i) {
        if (!IsWindow(hwnd)) {
            return MakeResponse(0, ERROR_INVALID_WINDOW_HANDLE, 0, elevated, GetForegroundWindow());
        }
        stillMinimized = IsIconic(hwnd) != FALSE;
        currentFg = GetForegroundWindow();
        if (!stillMinimized && IsWindowOrOwnedPopup(hwnd, currentFg)) {
            activated = true;
            break;
        }
        if (!stillMinimized && !retriedAfterRestore && i >= 1) {
            retriedAfterRestore = true;
            target = ResolvePopupOrSelf(hwnd);
            if (!SetForegroundWindow(target)) {
                lastError = GetLastError();
            }
        }
        if (i + 1 < kRestorePollCount) {
            Sleep(kRestorePollDelayMs);
        }
    }

    return MakeResponse(
        activated ? 1u : 0u,
        activated ? ERROR_SUCCESS : lastError,
        stillMinimized ? 1u : 0u,
        elevated,
        currentFg);
}

bool ReadExactOverlapped(HANDLE pipe, HANDLE parentHandle, HANDLE ioEvent, void* buffer, DWORD size) {
    OVERLAPPED ov{};
    ov.hEvent = ioEvent;
    ResetEvent(ioEvent);

    DWORD bytesRead = 0;
    BOOL ok = ReadFile(pipe, buffer, size, &bytesRead, &ov);
    if (!ok) {
        if (GetLastError() != ERROR_IO_PENDING) {
            return false;
        }
        HANDLE waits[2] = { parentHandle, ioEvent };
        DWORD waitResult = WaitForMultipleObjects(2, waits, FALSE, kReadWriteTimeoutMs);
        if (waitResult != WAIT_OBJECT_0 + 1) {
            CancelAndDrainOverlapped(pipe, ov);
            return false;
        }
        if (!GetOverlappedResult(pipe, &ov, &bytesRead, FALSE)) {
            return false;
        }
    }
    return bytesRead == size;
}

bool WriteExactOverlapped(HANDLE pipe, HANDLE parentHandle, HANDLE ioEvent, const void* buffer, DWORD size) {
    OVERLAPPED ov{};
    ov.hEvent = ioEvent;
    ResetEvent(ioEvent);

    DWORD bytesWritten = 0;
    BOOL ok = WriteFile(pipe, buffer, size, &bytesWritten, &ov);
    if (!ok) {
        if (GetLastError() != ERROR_IO_PENDING) {
            return false;
        }
        HANDLE waits[2] = { parentHandle, ioEvent };
        DWORD waitResult = WaitForMultipleObjects(2, waits, FALSE, kReadWriteTimeoutMs);
        if (waitResult != WAIT_OBJECT_0 + 1) {
            CancelAndDrainOverlapped(pipe, ov);
            return false;
        }
        if (!GetOverlappedResult(pipe, &ov, &bytesWritten, FALSE)) {
            return false;
        }
    }
    return bytesWritten == size;
}

} // namespace

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    DWORD parentPid = 0;
    std::wstring pipeShortName;
    if (!ParseCommandLine(parentPid, pipeShortName)) {
        return 2;
    }

    const DWORD selfPid = GetCurrentProcessId();
    if (parentPid == selfPid) {
        return 2;
    }

    DWORD selfSessionId = 0;
    DWORD parentSessionId = 0;
    if (!ProcessIdToSessionId(selfPid, &selfSessionId)
        || !ProcessIdToSessionId(parentPid, &parentSessionId)
        || selfSessionId != parentSessionId) {
        return 3;
    }

    HandleGuard parentHandle(OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, parentPid));
    if (!parentHandle.valid()) {
        return 4;
    }
    if (WaitForSingleObject(parentHandle.handle, 0) == WAIT_OBJECT_0) {
        return 0;
    }

    std::wstring selfSid;
    if (!QueryProcessUserSidString(GetCurrentProcess(), selfSid)) {
        return 5;
    }
    std::wstring parentSid;
    if (!QueryProcessUserSidString(parentHandle.handle, parentSid)) {
        return 5;
    }

    std::wstring sddl = L"D:(A;;GA;;;" + selfSid + L")";
    if (parentSid != selfSid) {
        sddl += L"(A;;GA;;;" + parentSid + L")";
    }
    PSECURITY_DESCRIPTOR rawSd = nullptr;
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(
            sddl.c_str(), SDDL_REVISION_1, &rawSd, nullptr)) {
        return 6;
    }

    SECURITY_ATTRIBUTES sa{};
    sa.nLength = sizeof(sa);
    sa.lpSecurityDescriptor = rawSd;
    sa.bInheritHandle = FALSE;

    const std::wstring fullPipePath = L"\\\\.\\pipe\\" + pipeShortName;
    HandleGuard ioEvent(CreateEventW(nullptr, TRUE, FALSE, nullptr));
    if (!ioEvent.valid()) {
        LocalFree(rawSd);
        return 7;
    }

    const bool elevated = IsCurrentProcessElevated();
    bool shouldShutdown = false;

    while (!shouldShutdown) {
        if (WaitForSingleObject(parentHandle.handle, 0) == WAIT_OBJECT_0) {
            break;
        }

        HandleGuard pipe(CreateNamedPipeW(
            fullPipePath.c_str(),
            PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED | FILE_FLAG_FIRST_PIPE_INSTANCE,
            PIPE_TYPE_MESSAGE | PIPE_READMODE_MESSAGE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
            1,
            kPipeBufferSize,
            kPipeBufferSize,
            0,
            &sa));

        if (!pipe.valid()) {
            // Brief retry in case the previous handle is still tearing down.
            if (WaitForSingleObject(parentHandle.handle, 50) == WAIT_OBJECT_0) {
                break;
            }
            continue;
        }

        OVERLAPPED connectOv{};
        connectOv.hEvent = ioEvent.handle;
        ResetEvent(ioEvent.handle);

        BOOL connected = ConnectNamedPipe(pipe.handle, &connectOv);
        if (!connected) {
            const DWORD err = GetLastError();
            if (err == ERROR_IO_PENDING) {
                HANDLE waits[2] = { parentHandle.handle, ioEvent.handle };
                DWORD waitResult = WaitForMultipleObjects(2, waits, FALSE, INFINITE);
                if (waitResult == WAIT_OBJECT_0) {
                    CancelAndDrainOverlapped(pipe.handle, connectOv);
                    break;
                }
                if (waitResult != WAIT_OBJECT_0 + 1) {
                    CancelAndDrainOverlapped(pipe.handle, connectOv);
                    break;
                }
                DWORD dummy = 0;
                if (!GetOverlappedResult(pipe.handle, &connectOv, &dummy, FALSE)) {
                    continue;
                }
            } else if (err != ERROR_PIPE_CONNECTED) {
                continue;
            }
        }

        ULONG clientPid = 0;
        if (!GetNamedPipeClientProcessId(pipe.handle, &clientPid) || clientPid != parentPid) {
            DisconnectNamedPipe(pipe.handle);
            continue;
        }

        HelperRequest request{};
        if (ReadExactOverlapped(pipe.handle, parentHandle.handle, ioEvent.handle, &request, sizeof(request))) {
            HelperResponse response = HandleRequest(
                request, parentPid, selfPid, selfSessionId, elevated, shouldShutdown);
            WriteExactOverlapped(pipe.handle, parentHandle.handle, ioEvent.handle, &response, sizeof(response));
            FlushFileBuffers(pipe.handle);
        }

        DisconnectNamedPipe(pipe.handle);
    }

    LocalFree(rawSd);
    return 0;
}
