#include "Common.h"
#include <stdarg.h>
#include <stdio.h>

HRESULT FieldDescriptorCoAllocCopy(const CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR& src, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** dst)
{
    *dst = nullptr;
    auto* d = static_cast<CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR*>(CoTaskMemAlloc(sizeof(CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR)));
    if (!d) return E_OUTOFMEMORY;
    d->dwFieldID = src.dwFieldID;
    d->cpft = src.cpft;
    d->guidFieldType = src.guidFieldType;
    d->pszLabel = nullptr;
    if (src.pszLabel)
    {
        HRESULT hr = SHStrDupW(src.pszLabel, &d->pszLabel);
        if (FAILED(hr)) { CoTaskMemFree(d); return hr; }
    }
    *dst = d;
    return S_OK;
}

HRESULT RetrieveNegotiateAuthPackage(ULONG* pulAuthPackage)
{
    HANDLE hLsa = nullptr;
    NTSTATUS status = LsaConnectUntrusted(&hLsa);
    if (status != 0) return HRESULT_FROM_NT(status);
    LSA_STRING name;
    char pkg[] = NEGOSSP_NAME_A;
    name.Buffer = pkg;
    name.Length = (USHORT)strlen(pkg);
    name.MaximumLength = name.Length + 1;
    ULONG id = 0;
    status = LsaLookupAuthenticationPackage(hLsa, &name, &id);
    LsaDeregisterLogonProcess(hLsa);
    if (status != 0) return HRESULT_FROM_NT(status);
    *pulAuthPackage = id;
    return S_OK;
}

// Protects the password with CredProtect (as the Windows sample providers do), unless it already is.
static HRESULT ProtectPassword(const std::wstring& plain, std::wstring& out)
{
    out.clear();
    if (plain.empty()) return S_OK;
    std::wstring copy = plain;
    CRED_PROTECTION_TYPE type;
    if (CredIsProtectedW(&copy[0], &type) && type != CredUnprotected)
    {
        out = plain;
        SecureClear(copy);
        return S_OK;
    }
    DWORD cch = 0;
    CredProtectW(FALSE, &copy[0], (DWORD)copy.size() + 1, nullptr, &cch, nullptr);
    if (GetLastError() != ERROR_INSUFFICIENT_BUFFER || cch == 0) { SecureClear(copy); return HRESULT_FROM_WIN32(GetLastError()); }
    std::wstring buf(cch, L'\0');
    if (!CredProtectW(FALSE, &copy[0], (DWORD)copy.size() + 1, &buf[0], &cch, nullptr))
    {
        DWORD e = GetLastError();
        SecureClear(copy); SecureClear(buf);
        return HRESULT_FROM_WIN32(e);
    }
    SecureClear(copy);
    buf.resize(wcslen(buf.c_str()));
    out = buf;
    SecureClear(buf);
    return S_OK;
}

// Packs a KERB_INTERACTIVE_UNLOCK_LOGON with its strings placed after the struct, the pointers turned into
// offsets, as LogonUI and LSA expect.
HRESULT BuildKerbLogonSerialization(CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus, const std::wstring& domain,
    const std::wstring& user, const std::wstring& password, BYTE** ppb, DWORD* pcb)
{
    *ppb = nullptr; *pcb = 0;
    std::wstring protectedPw;
    HRESULT hr = ProtectPassword(password, protectedPw);
    if (FAILED(hr)) return hr;

    const size_t cbDomain = domain.size() * sizeof(wchar_t);
    const size_t cbUser = user.size() * sizeof(wchar_t);
    const size_t cbPw = protectedPw.size() * sizeof(wchar_t);
    if (cbDomain > 0xFFFE || cbUser > 0xFFFE || cbPw > 0xFFFE) { SecureClear(protectedPw); return E_INVALIDARG; }

    const DWORD cb = (DWORD)(sizeof(KERB_INTERACTIVE_UNLOCK_LOGON) + cbDomain + cbUser + cbPw);
    BYTE* pb = static_cast<BYTE*>(CoTaskMemAlloc(cb));
    if (!pb) { SecureClear(protectedPw); return E_OUTOFMEMORY; }
    ZeroMemory(pb, cb);

    auto* pkiul = reinterpret_cast<KERB_INTERACTIVE_UNLOCK_LOGON*>(pb);
    KERB_INTERACTIVE_LOGON* pkil = &pkiul->Logon;
    pkil->MessageType = (cpus == CPUS_UNLOCK_WORKSTATION) ? KerbWorkstationUnlockLogon : KerbInteractiveLogon;

    BYTE* p = pb + sizeof(KERB_INTERACTIVE_UNLOCK_LOGON);
    auto place = [&](UNICODE_STRING& us, const std::wstring& s, size_t bytes)
    {
        us.Length = (USHORT)bytes;
        us.MaximumLength = (USHORT)bytes;
        if (bytes) CopyMemory(p, s.data(), bytes);
        us.Buffer = (PWSTR)(p - pb); // offset from the start of the buffer
        p += bytes;
    };
    place(pkil->LogonDomainName, domain, cbDomain);
    place(pkil->UserName, user, cbUser);
    place(pkil->Password, protectedPw, cbPw);
    SecureClear(protectedPw);

    *ppb = pb; *pcb = cb;
    return S_OK;
}

std::wstring ModuleDirectory()
{
    wchar_t path[MAX_PATH] = {};
    DWORD n = GetModuleFileNameW(g_hinst, path, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) return L"";
    std::wstring s(path);
    size_t slash = s.find_last_of(L'\\');
    return slash == std::wstring::npos ? L"" : s.substr(0, slash);
}

// Two kill switches that work even when nothing else does:
//   HKLM\SOFTWARE\EyeUnlock  DisableTile (DWORD) = 1
//   a file named EyeUnlock.disable in the root of the Windows drive (easy to create from the recovery console)
bool IsDisabledByAdmin()
{
    DWORD value = 0, cb = sizeof(value);
    if (RegGetValueW(HKEY_LOCAL_MACHINE, EYEUNLOCK_REG_KEY, L"DisableTile", RRF_RT_REG_DWORD, nullptr, &value, &cb) == ERROR_SUCCESS && value != 0)
        return true;
    wchar_t drive[MAX_PATH] = {};
    if (GetEnvironmentVariableW(L"SystemDrive", drive, MAX_PATH) == 0) StringCchCopyW(drive, MAX_PATH, L"C:");
    std::wstring kill = std::wstring(drive) + L"\\" + EYEUNLOCK_KILL_FILE;
    return GetFileAttributesW(kill.c_str()) != INVALID_FILE_ATTRIBUTES;
}

void Log(const wchar_t* fmt, ...)
{
    wchar_t programData[MAX_PATH] = {};
    if (GetEnvironmentVariableW(L"ProgramData", programData, MAX_PATH) == 0) return;
    std::wstring dir = std::wstring(programData) + L"\\EyeUnlock\\logs";
    std::wstring file = dir + L"\\provider.log";
    CreateDirectoryW((std::wstring(programData) + L"\\EyeUnlock").c_str(), nullptr);
    CreateDirectoryW(dir.c_str(), nullptr);

    WIN32_FILE_ATTRIBUTE_DATA fad;
    if (GetFileAttributesExW(file.c_str(), GetFileExInfoStandard, &fad) && fad.nFileSizeLow > 512 * 1024)
        MoveFileExW(file.c_str(), (file + L".old").c_str(), MOVEFILE_REPLACE_EXISTING);

    wchar_t msg[1024];
    va_list args;
    va_start(args, fmt);
    StringCchVPrintfW(msg, ARRAYSIZE(msg), fmt, args);
    va_end(args);
    SYSTEMTIME st; GetLocalTime(&st);
    wchar_t line[1200];
    StringCchPrintfW(line, ARRAYSIZE(line), L"%04d-%02d-%02d %02d:%02d:%02d [%lu] %s\r\n",
        st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, GetCurrentThreadId(), msg);
    int cb = WideCharToMultiByte(CP_UTF8, 0, line, -1, nullptr, 0, nullptr, nullptr);
    if (cb <= 1) return;
    std::string utf8(cb - 1, '\0');
    WideCharToMultiByte(CP_UTF8, 0, line, -1, &utf8[0], cb, nullptr, nullptr);
    HANDLE h = CreateFileW(file.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return;
    DWORD written;
    WriteFile(h, utf8.data(), (DWORD)utf8.size(), &written, nullptr);
    CloseHandle(h);
}

// Draws the tile's picture: a simple eye on a blue square.
HBITMAP CreateTileBitmap()
{
    const int size = 128;
    BITMAPINFO bmi = {};
    bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bmi.bmiHeader.biWidth = size;
    bmi.bmiHeader.biHeight = -size;
    bmi.bmiHeader.biPlanes = 1;
    bmi.bmiHeader.biBitCount = 32;
    bmi.bmiHeader.biCompression = BI_RGB;
    void* bits = nullptr;
    HDC screen = GetDC(nullptr);
    HBITMAP bmp = CreateDIBSection(screen, &bmi, DIB_RGB_COLORS, &bits, nullptr, 0);
    HDC dc = CreateCompatibleDC(screen);
    ReleaseDC(nullptr, screen);
    if (!bmp || !dc) { if (dc) DeleteDC(dc); return bmp; }
    HGDIOBJ old = SelectObject(dc, bmp);

    RECT all = { 0, 0, size, size };
    HBRUSH bg = CreateSolidBrush(RGB(0, 103, 192));
    FillRect(dc, &all, bg);
    DeleteObject(bg);

    HPEN none = (HPEN)GetStockObject(NULL_PEN);
    SelectObject(dc, none);
    HBRUSH white = CreateSolidBrush(RGB(255, 255, 255));
    SelectObject(dc, white);
    POINT almond[] = { {14, 64}, {40, 36}, {64, 30}, {88, 36}, {114, 64}, {88, 92}, {64, 98}, {40, 92} };
    Polygon(dc, almond, ARRAYSIZE(almond));
    HBRUSH iris = CreateSolidBrush(RGB(40, 140, 90));
    SelectObject(dc, iris);
    Ellipse(dc, 42, 42, 86, 86);
    HBRUSH pupil = CreateSolidBrush(RGB(10, 10, 10));
    SelectObject(dc, pupil);
    Ellipse(dc, 54, 54, 74, 74);
    SelectObject(dc, white);
    Ellipse(dc, 58, 56, 65, 63);

    SelectObject(dc, old);
    DeleteObject(white); DeleteObject(iris); DeleteObject(pupil);
    DeleteDC(dc);
    // make every pixel opaque (GDI leaves alpha at 0)
    DWORD* px = static_cast<DWORD*>(bits);
    for (int i = 0; i < size * size; i++) px[i] |= 0xFF000000;
    return bmp;
}

void SecureClear(std::wstring& s)
{
    if (!s.empty()) SecureZeroMemory(&s[0], s.size() * sizeof(wchar_t));
    s.clear();
}
