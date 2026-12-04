#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <shellapi.h>
#include <shlobj_core.h>
#include <cstdlib>
#include <cstring>
#include <cwchar>
#include <string>
#include <vector>

namespace
{
constexpr long long DotNetEpochOffsetTicks = 504911232000000000LL;
constexpr DWORD RestoreWaitTimeoutMs = 20000;
constexpr DWORD MaxJournalBytes = 65536;

bool ParseHexRunId(const wchar_t* input, std::wstring& lowerHex)
{
    if (!input) return false;
    lowerHex.clear();
    lowerHex.reserve(32);
    for (size_t i = 0; input[i] != L'\0'; ++i)
    {
        wchar_t ch = input[i];
        if (ch >= L'0' && ch <= L'9') lowerHex.push_back(ch);
        else if (ch >= L'a' && ch <= L'f') lowerHex.push_back(ch);
        else if (ch >= L'A' && ch <= L'F') lowerHex.push_back(static_cast<wchar_t>(ch - L'A' + L'a'));
        else return false;
        if (lowerHex.size() > 32) return false;
    }
    return lowerHex.size() == 32;
}

std::wstring ResolveOwnDirectory()
{
    std::vector<wchar_t> buffer(MAX_PATH, L'\0');
    while (true)
    {
        DWORD copied = GetModuleFileNameW(nullptr, buffer.data(), static_cast<DWORD>(buffer.size()));
        if (copied == 0) return L"";
        if (copied < buffer.size() - 1)
        {
            std::wstring full(buffer.data(), copied);
            size_t slash = full.find_last_of(L"\\/");
            return slash == std::wstring::npos ? L"" : full.substr(0, slash);
        }
        if (buffer.size() >= 32768) return L"";
        buffer.resize(buffer.size() * 2, L'\0');
    }
}

std::wstring ResolveJournalPath(const wchar_t* testJournalArg)
{
    if (testJournalArg && testJournalArg[0] != L'\0')
    {
        wchar_t tempDir[MAX_PATH] = {};
        DWORD tempLen = GetTempPathW(MAX_PATH, tempDir);
        wchar_t fullTest[MAX_PATH] = {};
        DWORD fullLen = GetFullPathNameW(testJournalArg, MAX_PATH, fullTest, nullptr);
        if (tempLen > 0 && tempLen < MAX_PATH && fullLen > tempLen && fullLen < MAX_PATH
            && _wcsnicmp(fullTest, tempDir, tempLen) == 0)
        {
            return std::wstring(fullTest, fullLen);
        }
    }

    PWSTR knownPath = nullptr;
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &knownPath)) && knownPath)
    {
        std::wstring base(knownPath);
        CoTaskMemFree(knownPath);
        if (!base.empty())
        {
            return base + L"\\BingLanWidgets\\taskbar-full-hide-recovery.json";
        }
    }

    wchar_t envBuf[MAX_PATH] = {};
    DWORD len = GetEnvironmentVariableW(L"LOCALAPPDATA", envBuf, MAX_PATH);
    if (len > 0 && len < MAX_PATH)
    {
        return std::wstring(envBuf, len) + L"\\BingLanWidgets\\taskbar-full-hide-recovery.json";
    }
    return L"";
}

std::wstring EncodeHexBytes(const std::string& raw)
{
    static constexpr wchar_t HexDigits[] = L"0123456789abcdef";
    std::wstring out;
    out.reserve(raw.size() * 2);
    for (unsigned char byte : raw)
    {
        out.push_back(HexDigits[(byte >> 4) & 0x0F]);
        out.push_back(HexDigits[byte & 0x0F]);
    }
    return out;
}

int RunManagedRestore(const std::string* knownJournalBytes = nullptr)
{
    std::wstring dir = ResolveOwnDirectory();
    if (dir.empty()) return 1;
    std::wstring exe = dir + L"\\BingLan.exe";
    std::wstring cmd = L"\"" + exe + L"\" --restore-taskbar-guard";
    if (knownJournalBytes && !knownJournalBytes->empty())
    {
        cmd += L" ";
        cmd += EncodeHexBytes(*knownJournalBytes);
    }
    std::vector<wchar_t> mutableCmd(cmd.begin(), cmd.end());
    mutableCmd.push_back(L'\0');

    STARTUPINFOW si = {};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi = {};
    if (!CreateProcessW(
            exe.c_str(),
            mutableCmd.data(),
            nullptr,
            nullptr,
            FALSE,
            CREATE_NO_WINDOW,
            nullptr,
            dir.c_str(),
            &si,
            &pi))
    {
        return 1;
    }

    DWORD waitResult = WaitForSingleObject(pi.hProcess, RestoreWaitTimeoutMs);
    DWORD exitCode = 1;
    if (waitResult != WAIT_OBJECT_0 || !GetExitCodeProcess(pi.hProcess, &exitCode))
    {
        exitCode = 1;
    }
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return static_cast<int>(exitCode);
}

enum class JournalReadStatus
{
    Missing,
    Valid,
    CorruptOrError
};

struct JournalRecord
{
    std::wstring RunHex;
    DWORD HostPid = 0;
    long long HostStartedUtcTicks = 0;
    std::string RawJson;
};

const char* FindJsonFieldValue(const std::string& json, const char* fieldName)
{
    std::string needle = std::string("\"") + fieldName + "\"";
    size_t pos = json.find(needle);
    if (pos == std::string::npos) return nullptr;
    pos += needle.size();
    while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t' || json[pos] == '\r' || json[pos] == '\n')) ++pos;
    if (pos >= json.size() || json[pos] != ':') return nullptr;
    ++pos;
    while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t' || json[pos] == '\r' || json[pos] == '\n')) ++pos;
    return pos < json.size() ? json.c_str() + pos : nullptr;
}

bool ParseJsonInt64(const std::string& json, const char* fieldName, long long& value)
{
    const char* p = FindJsonFieldValue(json, fieldName);
    if (!p) return false;
    char* end = nullptr;
    errno = 0;
    long long parsed = std::strtoll(p, &end, 10);
    if (end == p || errno == ERANGE) return false;
    if (*end != '\0' && *end != ',' && *end != '}' && *end != ' ' && *end != '\t' && *end != '\r' && *end != '\n')
    {
        return false;
    }
    value = parsed;
    return true;
}

bool ParseJsonGuidHex(const std::string& json, const char* fieldName, std::wstring& outHex)
{
    const char* p = FindJsonFieldValue(json, fieldName);
    if (!p || *p != '"') return false;
    ++p;
    outHex.clear();
    outHex.reserve(32);
    while (*p != '\0' && *p != '"')
    {
        char ch = *p++;
        if (ch == '-') continue;
        if (ch >= '0' && ch <= '9') outHex.push_back(static_cast<wchar_t>(ch));
        else if (ch >= 'a' && ch <= 'f') outHex.push_back(static_cast<wchar_t>(ch));
        else if (ch >= 'A' && ch <= 'F') outHex.push_back(static_cast<wchar_t>(ch - 'A' + 'a'));
        else return false;
        if (outHex.size() > 32) return false;
    }
    return *p == '"' && outHex.size() == 32;
}

JournalReadStatus ReadJournal(const std::wstring& path, JournalRecord& outRecord)
{
    if (path.empty()) return JournalReadStatus::Missing;
    HANDLE file = CreateFileW(
        path.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (file == INVALID_HANDLE_VALUE)
    {
        DWORD err = GetLastError();
        if (err == ERROR_FILE_NOT_FOUND || err == ERROR_PATH_NOT_FOUND)
        {
            return JournalReadStatus::Missing;
        }
        return JournalReadStatus::CorruptOrError;
    }

    LARGE_INTEGER size = {};
    if (!GetFileSizeEx(file, &size) || size.QuadPart <= 0 || size.QuadPart > MaxJournalBytes)
    {
        CloseHandle(file);
        return JournalReadStatus::CorruptOrError;
    }

    std::string content(static_cast<size_t>(size.QuadPart), '\0');
    DWORD bytesRead = 0;
    BOOL ok = ReadFile(file, content.data(), static_cast<DWORD>(content.size()), &bytesRead, nullptr);
    CloseHandle(file);
    if (!ok || bytesRead != content.size())
    {
        return JournalReadStatus::CorruptOrError;
    }

    long long pidValue = 0;
    long long flagsValue = 0;
    if (!ParseJsonGuidHex(content, "RunId", outRecord.RunHex)
        || !ParseJsonInt64(content, "HostPid", pidValue)
        || pidValue <= 0
        || pidValue > 0xFFFFFFFFLL
        || !ParseJsonInt64(content, "HostStartedUtcTicks", outRecord.HostStartedUtcTicks)
        || outRecord.HostStartedUtcTicks <= 0
        || !ParseJsonInt64(content, "OriginalAppBarFlags", flagsValue))
    {
        return JournalReadStatus::CorruptOrError;
    }

    outRecord.HostPid = static_cast<DWORD>(pidValue);
    outRecord.RawJson = std::move(content);
    return JournalReadStatus::Valid;
}

bool DoesHostMatchCreationTicks(HANDLE host, long long expectedUtcTicks)
{
    if (WaitForSingleObject(host, 0) != WAIT_TIMEOUT)
    {
        return false;
    }
    FILETIME createFt = {}, exitFt = {}, kernelFt = {}, userFt = {};
    if (!GetProcessTimes(host, &createFt, &exitFt, &kernelFt, &userFt))
    {
        return false;
    }
    ULARGE_INTEGER raw = {};
    raw.LowPart = createFt.dwLowDateTime;
    raw.HighPart = createFt.dwHighDateTime;
    long long actualUtcTicks = static_cast<long long>(raw.QuadPart) + DotNetEpochOffsetTicks;
    return actualUtcTicks == expectedUtcTicks;
}

int WatchHost(const std::wstring& runLower, const wchar_t* testJournalArg, bool skipRestoreForTest)
{
    JournalRecord record;
    JournalReadStatus status = ReadJournal(ResolveJournalPath(testJournalArg), record);
    if (status == JournalReadStatus::Missing)
    {
        return 1;
    }
    if (status == JournalReadStatus::CorruptOrError)
    {
        return skipRestoreForTest ? 3 : RunManagedRestore();
    }
    if (record.RunHex != runLower)
    {
        return 1;
    }

    HANDLE host = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, record.HostPid);
    std::wstring stopName = L"Local\\BingLan.TaskbarFullHide.Stop." + runLower;
    HANDLE stop = OpenEventW(SYNCHRONIZE, FALSE, stopName.c_str());

    if (host != nullptr && stop != nullptr && DoesHostMatchCreationTicks(host, record.HostStartedUtcTicks))
    {
        std::wstring readyName = L"Local\\BingLan.TaskbarFullHide.Ready." + runLower;
        HANDLE ready = OpenEventW(EVENT_MODIFY_STATE, FALSE, readyName.c_str());
        if (ready != nullptr)
        {
            SetEvent(ready);
            CloseHandle(ready);
        }

        HANDLE handles[2] = { stop, host };
        DWORD waitResult = WaitForMultipleObjects(2, handles, FALSE, INFINITE);
        CloseHandle(stop);
        CloseHandle(host);

        if (waitResult == WAIT_OBJECT_0)
        {
            return 0;
        }
        return skipRestoreForTest ? 3 : RunManagedRestore(&record.RawJson);
    }

    if (stop != nullptr) CloseHandle(stop);
    if (host != nullptr) CloseHandle(host);
    return skipRestoreForTest ? 3 : RunManagedRestore(&record.RawJson);
}
} // namespace

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (!argv) return 2;

    int exitCode = 2;
    if (argc == 2 && std::wcscmp(argv[1], L"--restore-taskbar") == 0)
    {
        exitCode = RunManagedRestore();
    }
    else if (argc >= 3 && std::wcscmp(argv[1], L"--watch-taskbar-host") == 0)
    {
        std::wstring runLower;
        if (ParseHexRunId(argv[2], runLower))
        {
            const wchar_t* testJournal = nullptr;
            bool skipRestoreForTest = false;
            for (int i = 3; i < argc; ++i)
            {
                if (std::wcscmp(argv[i], L"--test-journal") == 0 && i + 1 < argc)
                {
                    testJournal = argv[++i];
                }
                else if (std::wcscmp(argv[i], L"--test-no-restore") == 0)
                {
                    skipRestoreForTest = true;
                }
            }
            exitCode = WatchHost(runLower, testJournal, skipRestoreForTest);
        }
    }

    LocalFree(argv);
    return exitCode;
}
