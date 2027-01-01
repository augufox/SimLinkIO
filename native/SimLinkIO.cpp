#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <shlobj.h>
#include <cstdio>
#include <filesystem>
#include <string>
#include <vector>
#pragma comment(lib, "shell32.lib")

namespace {
namespace fs = std::filesystem;
constexpr int maxFile = 8 * 1024 * 1024;
constexpr int maxPath = 128 * 1024;
constexpr int capacity = maxFile + maxPath;
constexpr uintptr_t alignment = 1024 * 1024;
enum Result { Success = 1, Invalid = -2, TimedOut = -5, OpenFailed = -6, WriteFailed = -7,
              ReadFailed = -8, DeleteFailed = -9, CallFailed = -12, NotFound = -15,
              AccessDenied = -16, SharingViolation = -17, TooLarge = -18, NotEmpty = -19,
              BadEncoding = -20, PathUnavailable = -21, AlreadyExists = -23, AmbiguousPath = -24 };
enum class Command : LONG { Probe, FileExists, Read, Write, Append, DeleteFile, DirExists,
    CreateDir, RemoveDir, RemoveTree, Files, Folders, Documents, Mods, Temporary, CreateFileOnly,
    UserRoot, InstallRoot, Packages, Saves, CurrentGame,
    ModData, Size, Modified, CopyFileOnly, MoveFileOnly, MoveDir, Empty, Tree, Lines };
enum State : LONG { Idle = 0, Ready = 1, Done = 2, Working = 3 };

struct Mailbox {
    DWORD magic, version;
    uintptr_t address;
    LONG challenge;
    volatile LONG ack, state;
    LONG id, length, result, limit;
    Command op;
    LONG pathLength, response;
    DWORD error;
    LONG reserved[2];
    char data[capacity];
};
static_assert(sizeof(Mailbox) == 64 + capacity, "Expected x86 mailbox layout");

struct Job {
    int id, length;
    char input[4096];
};

int RoundTrip(const Job& job, char* output)
{
    wchar_t temp[MAX_PATH + 1]{};
    DWORD length = GetTempPathW(MAX_PATH + 1, temp);
    if (!length || length > MAX_PATH) return OpenFailed;
    wchar_t path[MAX_PATH]{};
    if (_snwprintf_s(path, _TRUNCATE, L"%lsSimLinkIO-读写-%lu-%d.tmp", temp,
                    GetCurrentProcessId(), job.id) < 0) return OpenFailed;

    // The probe owns only this newly created temporary file.
    HANDLE file = CreateFileW(path, GENERIC_READ | GENERIC_WRITE | DELETE, 0,
        nullptr, CREATE_NEW, FILE_ATTRIBUTE_TEMPORARY | FILE_FLAG_DELETE_ON_CLOSE, nullptr);
    if (file == INVALID_HANDLE_VALUE) return OpenFailed;
    DWORD count = 0;
    const DWORD size = static_cast<DWORD>(job.length);
    int result = WriteFailed;
    if (WriteFile(file, job.input, size, &count, nullptr) && count == size) {
        LARGE_INTEGER zero{};
        result = ReadFailed;
        if (SetFilePointerEx(file, zero, nullptr, FILE_BEGIN) &&
            ReadFile(file, output, size, &count, nullptr) && count == size)
            result = job.length;
    }
    if (!CloseHandle(file) || GetFileAttributesW(path) != INVALID_FILE_ATTRIBUTES ||
        GetLastError() != ERROR_FILE_NOT_FOUND) return DeleteFailed;
    return result;
}


struct Handle {
    HANDLE value;
    bool valid() const { return value != INVALID_HANDLE_VALUE; }
    bool close() {
        if (!valid()) return true;
        HANDLE old = value;
        value = INVALID_HANDLE_VALUE;
        return CloseHandle(old) != FALSE;
    }
    ~Handle() { close(); }
};

int Fail(Mailbox& m, int fallback, DWORD error = GetLastError())
{
    m.error = error;
    switch (error) {
    case ERROR_PATH_NOT_FOUND: case ERROR_FILE_NOT_FOUND: return NotFound;
    case ERROR_ACCESS_DENIED: return AccessDenied;
    case ERROR_SHARING_VIOLATION: case ERROR_LOCK_VIOLATION: return SharingViolation;
    case ERROR_FILE_EXISTS: case ERROR_ALREADY_EXISTS: return AlreadyExists;
    case ERROR_DIR_NOT_EMPTY: return NotEmpty;
    case ERROR_FILENAME_EXCED_RANGE: return TooLarge;
    default: return fallback;
    }
}

std::wstring DocumentsPath()
{
    wchar_t path[MAX_PATH]{};
    return SUCCEEDED(SHGetFolderPathW(nullptr, CSIDL_PERSONAL, nullptr, SHGFP_TYPE_CURRENT, path))
        ? path : L"";
}

std::wstring TemporaryPath()
{
    std::vector<wchar_t> path(32768);
    DWORD n = GetTempPathW(32768, path.data());
    return n && n < path.size() ? std::wstring(path.data(), n) + L"SimLinkIO" : L"";
}

std::wstring DecodeString(const char* data, int length)
{
    if (!length || length > maxPath || memchr(data, 0, length)) return {};
    int n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, data, length, nullptr, 0);
    if (!n || n >= 32760) return {};
    std::wstring path(n, L'\0');
    if (!MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, data, length, path.data(), n)) return {};
    return path;
}

std::wstring DecodePath(const char* data, int length)
{
    auto path = DecodeString(data, length);
    for (auto& ch : path) if (ch == L'/') ch = L'\\';
    while (path.size() > 3 && path.back() == L'\\') path.pop_back();
    return path;
}

int ReturnName(Mailbox& m, const std::wstring& name, bool separator = false)
{
    if (name.empty()) return PathUnavailable;
    const int space = maxFile - m.response - (separator ? 1 : 0);
    if (space <= 0) return TooLarge;
    int n = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, name.data(),
        static_cast<int>(name.size()), m.data + m.response, space, nullptr, nullptr);
    if (!n) return Fail(m, GetLastError() == ERROR_INSUFFICIENT_BUFFER ? TooLarge : BadEncoding);
    m.response += n;
    if (separator) m.data[m.response++] = 0;
    return Success;
}

bool CleanPath(const std::wstring& name)
{
    if (name.size() < 3 || !iswalpha(name[0]) || name[1] != L':' || name[2] != L'\\') return false;
    if (name.find_first_of(L":*?\"<>|", 2) != std::wstring::npos) return false;
    for (const auto& part : fs::path(name).relative_path()) {
        auto& component = part.native();
        if (component.empty() || component.back() == '.' || component.back() == ' ') return false;
    }
    return true;
}

bool IsUnder(const std::wstring& path, const std::wstring& parent)
{
    return !parent.empty() && path.size() > parent.size() && path[parent.size()] == L'\\'
        && _wcsnicmp(path.c_str(), parent.c_str(), parent.size()) == 0;
}

// Only data directories are writable. Reject links inside the data tree,
// including a linked data root. A linked Mods folder is fine for discovery.
bool AllowedDataPath(const std::wstring& name, bool allowRoot)
{
    const std::wstring docs = DocumentsPath();
    std::vector<std::wstring> roots{ TemporaryPath() };
    if (!docs.empty()) {
        roots.push_back(docs + L"\\SimLinkIO");
        const auto ea = docs + L"\\Electronic Arts";
        if (IsUnder(name, ea)) {
            const size_t split = name.find(L'\\', ea.size() + 1);
            if (split != std::wstring::npos) {
                roots.push_back(name.substr(0, split) + L"\\TownChronicle");
                roots.push_back(name.substr(0, split) + L"\\SimLinkIO");
            }
        }
    }
    for (const auto& root : roots) {
        if (root.empty()) continue;
        if (!IsUnder(name, root) && !(allowRoot && !_wcsicmp(name.c_str(), root.c_str()))) continue;
        size_t n = root.size();
        for (;;) {
            DWORD attr = GetFileAttributesW((L"\\\\?\\" + name.substr(0, n)).c_str());
            if (attr == INVALID_FILE_ATTRIBUTES) {
                DWORD error = GetLastError();
                return error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND;
            }
            if (attr & FILE_ATTRIBUTE_REPARSE_POINT) return false;
            if (n == name.size()) return true;
            n = name.find(L'\\', n + 1);
            if (n == std::wstring::npos) n = name.size();
        }
    }
    return false;
}

bool HasMods(const fs::path& mods)
{
    return fs::is_directory(mods / L"Packages") && fs::is_regular_file(mods / L"Resource.cfg");
}

// Check the game's own directories only. A new world may not have a save yet.
bool HasGameData(const fs::path& root)
{
    if (fs::is_directory(root / L"CurrentGame.sims3")) return true;
    const auto saves = root / L"Saves";
    if (!fs::is_directory(saves)) return false;
    for (const auto& entry : fs::directory_iterator(saves)) {
        if (!_wcsicmp(entry.path().extension().c_str(), L".sims3") && entry.is_directory())
            return true;
    }
    return false;
}

// Keep the logical Mods entrance even if it is a junction to another drive.
int DiscoverMods(const fs::path& ea, fs::path& found)
{
    found.clear();
    fs::path owner;
    std::vector<fs::path> partial;
    for (const auto& entry : fs::directory_iterator(ea)) {
        if (!entry.is_directory()) continue;
        const auto root = entry.path();
        const auto mods = root / L"Mods";
        if (!HasMods(mods)) continue;
        if (HasGameData(root)) {
            if (!owner.empty()) return AmbiguousPath;
            owner = mods;
        } else if (fs::is_directory(root / L"Saves") || fs::is_regular_file(root / L"Options.ini") ||
                   fs::is_regular_file(root / L"DeviceConfig.log")) {
            partial.push_back(mods);
        }
    }
    if (owner.empty()) return PathUnavailable;
    for (const auto& mods : partial)
        if (fs::equivalent(owner, mods)) return AmbiguousPath;
    found = owner;
    return Success;
}

int ResolveMods(Mailbox& m, const std::wstring& hint)
{
    if (m.pathLength) {
        if (!CleanPath(hint)) return Invalid;
        fs::path mods = fs::path(hint) / L"Mods";
        return HasMods(mods) ? ReturnName(m, mods.native()) : PathUnavailable;
    }
    auto docs = DocumentsPath();
    if (docs.empty()) return PathUnavailable;
    fs::path found;
    int status = DiscoverMods(fs::path(docs) / L"Electronic Arts", found);
    if (status != Success) return status;
    const auto root = found.parent_path();
    switch (m.op) {
    case Command::Mods: return ReturnName(m, found.native());
    case Command::UserRoot: return ReturnName(m, root.native());
    case Command::Packages: found /= L"Packages"; break;
    case Command::Saves: found = root / L"Saves"; break;
    case Command::CurrentGame: found = root / L"CurrentGame.sims3"; break;
    default: return Invalid;
    }
    return fs::is_directory(found) ? ReturnName(m, found.native()) : PathUnavailable;
}

int InstallRoot(Mailbox& m)
{
    std::wstring name(32768, L'\0');
    DWORD count = GetModuleFileNameW(nullptr, name.data(), static_cast<DWORD>(name.size()));
    if (!count || count >= name.size()) return PathUnavailable;
    name.resize(count);
    fs::path exe(name);
    const auto bin = exe.parent_path();
    const auto game = bin.parent_path();
    if ((_wcsicmp(exe.filename().c_str(), L"TS3W.exe") && _wcsicmp(exe.filename().c_str(), L"TS3.exe")) ||
        _wcsicmp(bin.filename().c_str(), L"Bin") || _wcsicmp(game.filename().c_str(), L"Game"))
        return PathUnavailable;
    return ReturnName(m, game.parent_path().native());
}

int ReadData(Mailbox& m, const fs::path& path)
{
    Handle file{CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE,
        nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr)};
    if (!file.valid()) return Fail(m, OpenFailed);
    LARGE_INTEGER size{};
    if (!GetFileSizeEx(file.value, &size)) return Fail(m, ReadFailed);
    if (size.QuadPart < 0 || size.QuadPart > maxFile) return TooLarge;
    DWORD count = 0;
    if (!ReadFile(file.value, m.data, size.LowPart, &count, nullptr)) return Fail(m, ReadFailed);
    if (count != size.LowPart) return ReadFailed;
    m.response = static_cast<LONG>(count);
    return Success;
}

int WriteData(Mailbox& m, const fs::path& path)
{
    fs::create_directories(path.parent_path());
    const bool append = m.op == Command::Append;
    fs::path target = path;
    if (!append) {
        target = path.parent_path() / (L".slio-" + std::to_wstring(GetCurrentProcessId()) +
            L"-" + std::to_wstring(GetTickCount64()) + L"-" + std::to_wstring(m.id) + L".tmp");
    }
    Handle file{CreateFileW(target.c_str(), append ? FILE_APPEND_DATA : GENERIC_WRITE,
        append ? FILE_SHARE_READ : 0, nullptr, append ? OPEN_ALWAYS : CREATE_NEW,
        FILE_ATTRIBUTE_NORMAL, nullptr)};
    if (!file.valid()) return Fail(m, OpenFailed);
    DWORD count = 0;
    int result = Success;
    if (!WriteFile(file.value, m.data + m.pathLength, m.length, &count, nullptr))
        result = Fail(m, WriteFailed);
    else if (count != static_cast<DWORD>(m.length)) result = WriteFailed;
    if (!file.close() && result == Success) result = Fail(m, WriteFailed);
    if (!append) {
        DWORD flags = m.op == Command::CreateFileOnly ? 0 : MOVEFILE_REPLACE_EXISTING;
        if (result == Success && !MoveFileExW(target.c_str(), path.c_str(), flags))
            result = Fail(m, WriteFailed);
        if (result != Success) DeleteFileW(target.c_str());
    }
    return result;
}

int RemoveTree(const fs::path& path, int depth)
{
    if (depth > 64) return TooLarge;
    const DWORD attr = GetFileAttributesW(path.c_str());
    if (attr == INVALID_FILE_ATTRIBUTES) return NotFound;
    if (attr & FILE_ATTRIBUTE_REPARSE_POINT) return AccessDenied;
    if (!(attr & FILE_ATTRIBUTE_DIRECTORY)) return Invalid;
    for (const auto& entry : fs::directory_iterator(path)) {
        const auto child = entry.path();
        DWORD flags = GetFileAttributesW(child.c_str());
        if (flags == INVALID_FILE_ATTRIBUTES || (flags & FILE_ATTRIBUTE_REPARSE_POINT)) return AccessDenied;
        if (flags & FILE_ATTRIBUTE_DIRECTORY) {
            int result = RemoveTree(child, depth + 1);
            if (result != Success) return result;
        } else if (!DeleteFileW(child.c_str())) return DeleteFailed;
    }
    return RemoveDirectoryW(path.c_str()) ? Success : DeleteFailed;
}

bool ValidModId(const std::wstring& id)
{
    if (id.empty() || id.size() > 128 || id.front() == L' ' || id.front() == L'.' ||
        id.back() == L'.' || id.back() == L' ' ||
        id.find_first_of(L"\\/:*?\"<>|~") != std::wstring::npos) return false;
    for (wchar_t ch : id) if (ch < 32) return false;
    auto stem = id.substr(0, id.find(L'.'));
    while (!stem.empty() && stem.back() == L' ') stem.pop_back();
    for (auto reserved : {L"CON", L"AUX", L"NUL", L"PRN", L"CONIN$", L"CONOUT$"})
        if (!_wcsicmp(stem.c_str(), reserved)) return false;
    if (stem.size() == 4 && (!_wcsnicmp(stem.c_str(), L"COM", 3) ||
                             !_wcsnicmp(stem.c_str(), L"LPT", 3)) &&
        wcschr(L"0123456789¹²³", stem.back())) return false;
    return true;
}

int ModDataDirectory(Mailbox& m)
{
    const auto id = DecodeString(m.data, m.pathLength);
    if (!ValidModId(id)) return Invalid;
    const auto docs = DocumentsPath();
    if (docs.empty()) return PathUnavailable;
    fs::path mods;
    const int result = DiscoverMods(fs::path(docs) / L"Electronic Arts", mods);
    if (result != Success) return result;
    const auto folder = mods.parent_path() / L"SimLinkIO" / id;
    if (!CleanPath(folder.native()) || !AllowedDataPath(folder.native(), false)) return AccessDenied;
    fs::create_directories(fs::path(L"\\\\?\\" + folder.native()));
    return ReturnName(m, folder.native());
}

int Transfer(Mailbox& m, const fs::path& source)
{
    const auto dest = DecodePath(m.data + m.pathLength, m.length);
    if (!CleanPath(dest)) return Invalid;
    if (!AllowedDataPath(dest, false)) return AccessDenied;
    const fs::path target(L"\\\\?\\" + dest);
    const bool directory = m.op == Command::MoveDir;
    if (directory && IsUnder(target.native(), source.native())) return Invalid;
    const DWORD attr = GetFileAttributesW(source.c_str());
    if (attr == INVALID_FILE_ATTRIBUTES) return Fail(m, OpenFailed);
    if (directory != ((attr & FILE_ATTRIBUTE_DIRECTORY) != 0)) return Invalid;
    if (GetFileAttributesW(target.c_str()) != INVALID_FILE_ATTRIBUTES) return AlreadyExists;
    if (m.op == Command::CopyFileOnly) {
        // Reuse the bounded reader and staged, exclusive writer. Never expose a partial copy.
        int result = ReadData(m, source);
        if (result != Success) return result;
        m.length = m.response;
        m.response = m.pathLength = 0;
        m.op = Command::CreateFileOnly;
        return WriteData(m, target);
    }
    return MoveFileExW(source.c_str(), target.c_str(), 0) ? Success : Fail(m, WriteFailed);
}

int ListTree(Mailbox& m, const fs::path& root)
{
    unsigned visited = 0;
    for (fs::recursive_directory_iterator it(root), end; it != end; ++it) {
        if (++visited > 16384 || it.depth() > 64) return TooLarge;
        const auto& child = it->path();
        const DWORD attr = GetFileAttributesW(child.c_str());
        if (attr == INVALID_FILE_ATTRIBUTES) return Fail(m, ReadFailed);
        if (attr & FILE_ATTRIBUTE_REPARSE_POINT) {
            it.disable_recursion_pending();
            continue;
        }
        if (attr & FILE_ATTRIBUTE_DIRECTORY) continue;
        int result = ReturnName(m, child.native().substr(root.native().size() + 1), true);
        if (result != Success) return result;
    }
    return Success;
}

int Execute(Mailbox& m)
{
    if (m.id <= 0 || m.length < 0 || m.length > maxFile ||
        m.pathLength < 0 || m.pathLength > maxPath) return Invalid;
    if (m.op == Command::Probe) {
        if (m.pathLength || m.length <= 0 || m.length > 4096) return Invalid;
        Job job{};
        job.id = m.id;
        job.length = m.length;
        memcpy(job.input, m.data, m.length);
        int n = RoundTrip(job, m.data);
        if (n < 0) return n;
        m.response = n;
        return Success;
    }
    if (m.op == Command::Documents) return ReturnName(m, DocumentsPath());
    if (m.op == Command::InstallRoot) return InstallRoot(m);
    if (m.op == Command::UserRoot || m.op == Command::Packages ||
        m.op == Command::Saves || m.op == Command::CurrentGame)
        return m.pathLength ? Invalid : ResolveMods(m, L"");
    if (m.op == Command::Temporary) return ReturnName(m, TemporaryPath());
    if (m.op == Command::ModData) return ModDataDirectory(m);
    const auto name = DecodePath(m.data, m.pathLength);
    if (m.op == Command::Mods) return ResolveMods(m, name);
    if (!CleanPath(name)) return Invalid;
    const fs::path path(L"\\\\?\\" + name);
    if (m.op == Command::FileExists || m.op == Command::DirExists) {
        DWORD attr = GetFileAttributesW(path.c_str());
        if (attr == INVALID_FILE_ATTRIBUTES) {
            DWORD error = GetLastError();
            if (error != ERROR_FILE_NOT_FOUND && error != ERROR_PATH_NOT_FOUND)
                return Fail(m, OpenFailed, error);
            m.data[0] = 0;
        } else {
            const bool directory = (attr & FILE_ATTRIBUTE_DIRECTORY) != 0;
            m.data[0] = directory == (m.op == Command::DirExists) ? 1 : 0;
        }
        m.response = 1;
        return Success;
    }
    const bool directoryOp = m.op == Command::Files || m.op == Command::Folders || m.op == Command::CreateDir ||
        m.op == Command::Empty || m.op == Command::Tree;
    if (!AllowedDataPath(name, directoryOp)) return AccessDenied;
    switch (m.op) {
    case Command::Read: case Command::Lines: return ReadData(m, path);
    case Command::CopyFileOnly: case Command::MoveFileOnly: case Command::MoveDir: return Transfer(m, path);
    case Command::Size: case Command::Modified: {
        WIN32_FILE_ATTRIBUTE_DATA info{};
        if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &info)) return Fail(m, ReadFailed);
        if (info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) return Invalid;
        ULONGLONG value = (static_cast<ULONGLONG>(info.nFileSizeHigh) << 32) | info.nFileSizeLow;
        if (m.op == Command::Modified) memcpy(&value, &info.ftLastWriteTime, sizeof(value));
        memcpy(m.data, &value, sizeof(value));
        m.response = sizeof(value);
        return Success;
    }
    case Command::Empty:
        if (!fs::is_directory(path)) return fs::exists(path) ? Invalid : NotFound;
        m.data[0] = fs::is_empty(path) ? 1 : 0;
        m.response = 1;
        return Success;
    case Command::Tree: return ListTree(m, path);
    case Command::Write: case Command::Append: case Command::CreateFileOnly: return WriteData(m, path);
    case Command::DeleteFile:
        return DeleteFileW(path.c_str()) ? Success : Fail(m, DeleteFailed);
    case Command::CreateDir:
        fs::create_directories(path);
        return Success;
    case Command::RemoveDir:
        return RemoveDirectoryW(path.c_str()) ? Success : Fail(m, DeleteFailed);
    case Command::RemoveTree:
        return RemoveTree(path, 0);
    case Command::Files: case Command::Folders:
        for (const auto& entry : fs::directory_iterator(path)) {
            if (entry.is_directory() != (m.op == Command::Folders)) continue;
            int result = ReturnName(m, entry.path().filename().native(), true);
            if (result != Success) return result;
        }
        return Success;
    default: return Invalid;
    }
}

// Only examine the aligned header in a committed, writable, private block.
// The managed side retains its allocation for the lifetime of the process.
Mailbox* Locate()
{
    SYSTEM_INFO info{};
    GetSystemInfo(&info);
    const uintptr_t maximum = reinterpret_cast<uintptr_t>(info.lpMaximumApplicationAddress);
    for (uintptr_t at = alignment; at < maximum - sizeof(Mailbox); ) {
        MEMORY_BASIC_INFORMATION region{};
        auto* box = reinterpret_cast<Mailbox*>(at);
        if (!VirtualQuery(box, &region, sizeof(region))) break;
        const uintptr_t end = reinterpret_cast<uintptr_t>(region.BaseAddress) + region.RegionSize;
        if (end <= at) break;
        if (region.State != MEM_COMMIT || region.Type != MEM_PRIVATE ||
            region.Protect != PAGE_READWRITE || end - at < sizeof(Mailbox)) {
            // No later offset in this region can fit the mailbox either.
            if (end > maximum - (alignment - 1)) break;
            at = (end + alignment - 1) & ~(alignment - 1);
            continue;
        }
        {
            __try {
                if (box->magic == 0x4F494C53 && box->version == 0x35584F42 &&
                    box->address == at && box->limit == capacity && box->challenge > 0 &&
                    box->state == Idle && box->ack == 0) {
                    InterlockedExchange(&box->ack, box->challenge ^ 0x534C4905);
                    return box;
                }
            } __except (EXCEPTION_EXECUTE_HANDLER) {
                // Allocation changed between the query and header read.
            }
        }
        if (at > maximum - alignment) break;
        at += alignment;
    }
    return nullptr;
}

DWORD WINAPI Worker(void*)
{
    HMODULE self = nullptr;
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                            reinterpret_cast<LPCWSTR>(&Worker), &self)) return 0;
    // Scripts normally load within seconds. After five minutes keep looking, but less often,
    // so that a very slow start still connects.
    Mailbox* box = Locate();
    for (int attempt = 0; !box; ++attempt) {
        Sleep(attempt < 300 ? 1000 : 5000);
        box = Locate();
    }
    // Short waits for bursts of synchronous calls, back off between bursts.
    Handle timer{CreateWaitableTimerExW(nullptr, nullptr, 2, TIMER_ALL_ACCESS)};
    ULONGLONG last = GetTickCount64();
    for (;;) {
        if (box->state != Ready ||
            InterlockedCompareExchange(&box->state, Working, Ready) != Ready) {
            LARGE_INTEGER interval{};
            interval.QuadPart = GetTickCount64() - last < 40 ? -2500 : -40000;
            if (timer.value && SetWaitableTimer(timer.value, &interval, 0, nullptr, nullptr, FALSE))
                WaitForSingleObject(timer.value, 10);
            else Sleep(1);
            continue;
        }
        box->error = 0;
        box->response = 0;
        const auto start = GetTickCount64();
        int result = CallFailed;
        try {
            result = Execute(*box);
        } catch (const fs::filesystem_error& ex) {
            result = Fail(*box, OpenFailed, ex.code().value());
        } catch (...) {
            result = CallFailed;
        }
        box->result = GetTickCount64() - start >= 5000 ? TimedOut : result;
        const bool mayReadNext = box->result == Success &&
            (box->op == Command::FileExists || box->op == Command::DirExists) && box->data[0] != 0;
        InterlockedExchange(&box->state, Done);
        last = GetTickCount64();
        // A synchronous Exists -> Read often arrives immediately after Done.
        // Give that handoff one short window, never spin while idle or on disk.
        if (mayReadNext) {
            for (int i = 0; i < 256 && box->state != Ready; ++i) YieldProcessor();
        }
    }
}
}

BOOL WINAPI DllMain(HINSTANCE, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) {
        HANDLE worker = CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr);
        if (!worker) return FALSE;
        CloseHandle(worker);
    }
    return TRUE;
}
