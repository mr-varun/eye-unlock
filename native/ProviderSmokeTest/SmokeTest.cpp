// Smoke test for EyeUnlockProvider.dll without a real sign-in screen. It plays both sides:
// it hosts a fake "EyeUnlock.Service" pipe (so this exe must be named EyeUnlock.Service.exe and sit next to the DLL,
// because the tile checks who owns the pipe), and it drives the provider the way LogonUI does.
// Build: see CMakeLists.txt. Run on Windows as administrator (it writes HKLM\SOFTWARE\EyeUnlock), or under Wine.
#define WIN32_LEAN_AND_MEAN
#define SECURITY_WIN32
#include <windows.h>
#include <credentialprovider.h>
#include <ntsecapi.h>
#include <wincred.h>
#include <wincrypt.h>
#include <stdio.h>
#include <string>
#include <vector>

static const CLSID CLSID_EyeUnlockProvider = { 0x68cbe292, 0x8721, 0x45fa, { 0x85, 0x2c, 0x3b, 0x2a, 0x9b, 0x82, 0x1f, 0x27 } };
static int g_failures = 0;
#define CHECK(cond, ...) do { if (cond) printf("  ok   " __VA_ARGS__); else { printf("  FAIL " __VA_ARGS__); g_failures++; } printf("\n"); } while (0)

static std::string B64(const std::wstring& w)
{
    int n = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), nullptr, 0, nullptr, nullptr);
    std::string u(n, '\0');
    WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), &u[0], n, nullptr, nullptr);
    DWORD cch = 0;
    CryptBinaryToStringA((const BYTE*)u.data(), (DWORD)u.size(), CRYPT_STRING_BASE64 | CRYPT_STRING_NOCRLF, nullptr, &cch);
    std::string out(cch, '\0');
    CryptBinaryToStringA((const BYTE*)u.data(), (DWORD)u.size(), CRYPT_STRING_BASE64 | CRYPT_STRING_NOCRLF, &out[0], &cch);
    out.resize(cch);
    return out;
}

// ---- fake service ----
static volatile LONG g_gotAuth = 0;
static DWORD WINAPI FakeService(LPVOID)
{
    HANDLE pipe = CreateNamedPipeW(L"\\\\.\\pipe\\EyeUnlock.Provider", PIPE_ACCESS_DUPLEX, PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT, 1, 4096, 4096, 0, nullptr);
    if (pipe == INVALID_HANDLE_VALUE) { printf("  fake service: CreateNamedPipe failed %lu\n", GetLastError()); return 1; }
    if (!ConnectNamedPipe(pipe, nullptr) && GetLastError() != ERROR_PIPE_CONNECTED) { CloseHandle(pipe); return 1; }
    char buf[256] = {}; DWORD read = 0;
    ReadFile(pipe, buf, sizeof(buf) - 1, &read, nullptr);
    if (strncmp(buf, "AUTH\n", 5) == 0) InterlockedExchange(&g_gotAuth, 1);
    std::string lines = "STATUS " + B64(L"Looking for you...") + "\n" + "NOOP\n" +
        "OK " + B64(L"varun@example.com") + " " + B64(L"MicrosoftAccount") + " " + B64(L"pässwörd 1") + "\n";
    DWORD written;
    WriteFile(pipe, lines.data(), (DWORD)lines.size(), &written, nullptr);
    FlushFileBuffers(pipe);
    Sleep(500);
    DisconnectNamedPipe(pipe);
    CloseHandle(pipe);
    return 0;
}

// ---- fakes for what LogonUI provides ----
struct FakeUser : ICredentialProviderUser
{
    LONG ref = 1; std::wstring sid;
    explicit FakeUser(const wchar_t* s) : sid(s) {}
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (riid == IID_IUnknown || riid == __uuidof(ICredentialProviderUser)) { *ppv = this; AddRef(); return S_OK; }
        *ppv = nullptr; return E_NOINTERFACE;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&ref); }
    IFACEMETHODIMP_(ULONG) Release() override { LONG r = InterlockedDecrement(&ref); if (!r) delete this; return r; }
    IFACEMETHODIMP GetSid(LPWSTR* s) override { size_t n = (sid.size() + 1) * 2; *s = (LPWSTR)CoTaskMemAlloc(n); memcpy(*s, sid.c_str(), n); return S_OK; }
    IFACEMETHODIMP GetProviderID(GUID* g) override { *g = GUID_NULL; return S_OK; }
    IFACEMETHODIMP GetStringValue(REFPROPERTYKEY, LPWSTR*) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetValue(REFPROPERTYKEY, PROPVARIANT*) override { return E_NOTIMPL; }
};

struct FakeUserArray : ICredentialProviderUserArray
{
    LONG ref = 1; std::vector<FakeUser*> users;
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (riid == IID_IUnknown || riid == __uuidof(ICredentialProviderUserArray)) { *ppv = this; AddRef(); return S_OK; }
        *ppv = nullptr; return E_NOINTERFACE;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&ref); }
    IFACEMETHODIMP_(ULONG) Release() override { return InterlockedDecrement(&ref); }
    IFACEMETHODIMP SetProviderFilter(REFGUID) override { return S_OK; }
    IFACEMETHODIMP GetAccountOptions(CREDENTIAL_PROVIDER_ACCOUNT_OPTIONS* o) override { *o = CPAO_NONE; return S_OK; }
    IFACEMETHODIMP GetCount(DWORD* c) override { *c = (DWORD)users.size(); return S_OK; }
    IFACEMETHODIMP GetAt(DWORD i, ICredentialProviderUser** u) override { users[i]->AddRef(); *u = users[i]; return S_OK; }
};

struct FakeProviderEvents : ICredentialProviderEvents
{
    LONG ref = 1; volatile LONG changed = 0;
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (riid == IID_IUnknown || riid == IID_ICredentialProviderEvents) { *ppv = this; AddRef(); return S_OK; }
        *ppv = nullptr; return E_NOINTERFACE;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&ref); }
    IFACEMETHODIMP_(ULONG) Release() override { return InterlockedDecrement(&ref); }
    IFACEMETHODIMP CredentialsChanged(UINT_PTR) override { InterlockedExchange(&changed, 1); return S_OK; }
};

struct FakeCredEvents : ICredentialProviderCredentialEvents
{
    LONG ref = 1; std::vector<std::wstring> statuses; DWORD uiThread = GetCurrentThreadId(); bool wrongThread = false;
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (riid == IID_IUnknown || riid == IID_ICredentialProviderCredentialEvents) { *ppv = this; AddRef(); return S_OK; }
        *ppv = nullptr; return E_NOINTERFACE;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&ref); }
    IFACEMETHODIMP_(ULONG) Release() override { return InterlockedDecrement(&ref); }
    IFACEMETHODIMP SetFieldState(ICredentialProviderCredential*, DWORD, CREDENTIAL_PROVIDER_FIELD_STATE) override { return S_OK; }
    IFACEMETHODIMP SetFieldInteractiveState(ICredentialProviderCredential*, DWORD, CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE) override { return S_OK; }
    IFACEMETHODIMP SetFieldString(ICredentialProviderCredential*, DWORD id, LPCWSTR s) override
    {
        if (GetCurrentThreadId() != uiThread) wrongThread = true;
        if (id == 2) statuses.push_back(s ? s : L"");
        return S_OK;
    }
    IFACEMETHODIMP SetFieldCheckbox(ICredentialProviderCredential*, DWORD, BOOL, LPCWSTR) override { return S_OK; }
    IFACEMETHODIMP SetFieldBitmap(ICredentialProviderCredential*, DWORD, HBITMAP) override { return S_OK; }
    IFACEMETHODIMP SetFieldComboBoxSelectedItem(ICredentialProviderCredential*, DWORD, DWORD) override { return S_OK; }
    IFACEMETHODIMP DeleteFieldComboBoxItem(ICredentialProviderCredential*, DWORD, DWORD) override { return S_OK; }
    IFACEMETHODIMP AppendFieldComboBoxItem(ICredentialProviderCredential*, DWORD, LPCWSTR) override { return S_OK; }
    IFACEMETHODIMP SetFieldSubmitButton(ICredentialProviderCredential*, DWORD, DWORD) override { return S_OK; }
    IFACEMETHODIMP OnCreatingWindow(HWND* h) override { *h = nullptr; return E_NOTIMPL; }
};

static void Pump(DWORD ms, volatile LONG* until)
{
    DWORD start = GetTickCount();
    while (GetTickCount() - start < ms && !(until && *until))
    {
        MSG m;
        while (PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE)) { TranslateMessage(&m); DispatchMessageW(&m); }
        Sleep(20);
    }
}

static std::wstring FromOffset(BYTE* base, const UNICODE_STRING& us)
{
    return std::wstring((wchar_t*)(base + (ULONG_PTR)us.Buffer), us.Length / sizeof(wchar_t));
}

int main()
{
    CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    const wchar_t* enrolled = L"S-1-5-21-111-222-333-1001";
    HKEY key;
    if (RegCreateKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\EyeUnlock", 0, nullptr, 0, KEY_ALL_ACCESS, nullptr, &key, nullptr) != ERROR_SUCCESS)
    { printf("Run as administrator (needs HKLM\\SOFTWARE\\EyeUnlock).\n"); return 2; }
    RegSetValueExW(key, L"EnrolledSid", 0, REG_SZ, (const BYTE*)enrolled, (DWORD)(wcslen(enrolled) + 1) * 2);
    RegDeleteValueW(key, L"DisableTile");

    wchar_t dir[MAX_PATH]; GetModuleFileNameW(nullptr, dir, MAX_PATH); *wcsrchr(dir, L'\\') = 0;
    std::wstring dllPath = std::wstring(dir) + L"\\EyeUnlockProvider.dll";
    HMODULE dll = LoadLibraryW(dllPath.c_str());
    printf("Loading %ls\n", dllPath.c_str());
    if (!dll) { printf("  FAIL LoadLibrary %lu\n", GetLastError()); return 1; }
    auto getClass = (HRESULT(STDAPICALLTYPE*)(REFCLSID, REFIID, void**))GetProcAddress(dll, "DllGetClassObject");
    CHECK(getClass != nullptr, "DllGetClassObject is exported");
    IClassFactory* factory = nullptr;
    CHECK(SUCCEEDED(getClass(CLSID_EyeUnlockProvider, IID_IClassFactory, (void**)&factory)), "class factory");
    ICredentialProvider* cp = nullptr;
    CHECK(SUCCEEDED(factory->CreateInstance(nullptr, IID_ICredentialProvider, (void**)&cp)), "provider created");

    printf("Scenario checks\n");
    CHECK(cp->SetUsageScenario(CPUS_CREDUI, 0) == E_NOTIMPL, "not used for UAC/credential prompts");
    CHECK(cp->SetUsageScenario(CPUS_CHANGE_PASSWORD, 0) == E_NOTIMPL, "not used for password change");
    CHECK(SUCCEEDED(cp->SetUsageScenario(CPUS_LOGON, 0)), "used for sign-in");

    FakeProviderEvents pe;
    cp->Advise(&pe, 42);
    DWORD fields = 0; cp->GetFieldDescriptorCount(&fields);
    CHECK(fields == 4, "4 fields");
    CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR* fd = nullptr;
    cp->GetFieldDescriptorAt(1, &fd);
    CHECK(fd && fd->cpft == CPFT_LARGE_TEXT && wcscmp(fd->pszLabel, L"Eye unlock") == 0, "label field");
    if (fd) { CoTaskMemFree(fd->pszLabel); CoTaskMemFree(fd); }

    DWORD count = 9, def = 0; BOOL autoLogon = TRUE;
    cp->GetCredentialCount(&count, &def, &autoLogon);
    CHECK(count == 0, "no tile before the user list arrives");

    printf("User filtering\n");
    ICredentialProviderSetUserArray* setUsers = nullptr;
    CHECK(SUCCEEDED(cp->QueryInterface(__uuidof(ICredentialProviderSetUserArray), (void**)&setUsers)), "supports the user list (V2)");
    FakeUserArray users;
    users.users.push_back(new FakeUser(L"S-1-5-21-111-222-333-1000"));
    users.users.push_back(new FakeUser(enrolled));
    setUsers->SetUserArray(&users);
    cp->GetCredentialCount(&count, &def, &autoLogon);
    CHECK(count == 1 && def == CREDENTIAL_PROVIDER_NO_DEFAULT && !autoLogon, "one tile, not auto-selected");
    ICredentialProviderCredential* cred = nullptr;
    cp->GetCredentialAt(0, &cred);
    ICredentialProviderCredential2* cred2 = nullptr;
    cred->QueryInterface(IID_ICredentialProviderCredential2, (void**)&cred2);
    LPWSTR sid = nullptr;
    if (cred2) cred2->GetUserSid(&sid);
    CHECK(sid && wcscmp(sid, enrolled) == 0, "tile belongs to the enrolled user");
    CoTaskMemFree(sid);
    HBITMAP bmp = nullptr;
    CHECK(SUCCEEDED(cred->GetBitmapValue(0, &bmp)) && bmp, "tile picture");
    if (bmp) DeleteObject(bmp);

    printf("Not ready yet\n");
    CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE resp; CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION ser; LPWSTR text = nullptr; CREDENTIAL_PROVIDER_STATUS_ICON icon;

    printf("Face check through the pipe\n");
    HANDLE svc = CreateThread(nullptr, 0, FakeService, nullptr, 0, nullptr);
    Sleep(200);
    FakeCredEvents ce;
    cred->Advise(&ce);
    BOOL al = TRUE;
    cred->SetSelected(&al);
    CHECK(!al, "not auto sign-in on select");
    Pump(8000, &pe.changed);
    CHECK(g_gotAuth == 1, "tile asked the service for a face check");
    CHECK(pe.changed == 1, "tile told LogonUI the credential is ready");
    CHECK(!ce.wrongThread, "status updates arrive on the UI thread");
    bool sawStatus = false;
    for (auto& s : ce.statuses) { printf("       status: %ls\n", s.c_str()); if (s == L"Looking for you...") sawStatus = true; }
    CHECK(sawStatus, "service status shown on the tile");
    cp->GetCredentialCount(&count, &def, &autoLogon);
    CHECK(count == 1 && def == 0 && autoLogon, "LogonUI is asked to sign in with it");

    HRESULT hr = cred->GetSerialization(&resp, &ser, &text, &icon);
    CHECK(SUCCEEDED(hr) && resp == CPGSR_RETURN_CREDENTIAL_FINISHED, "serialization produced (resp %d)", (int)resp);
    if (text) { printf("       text: %ls\n", text); CoTaskMemFree(text); text = nullptr; }
    if (resp == CPGSR_RETURN_CREDENTIAL_FINISHED)
    {
        CHECK(ser.clsidCredentialProvider == CLSID_EyeUnlockProvider, "serialization names our provider");
        auto* k = (KERB_INTERACTIVE_UNLOCK_LOGON*)ser.rgbSerialization;
        CHECK(k->Logon.MessageType == KerbInteractiveLogon, "interactive logon message");
        CHECK(FromOffset(ser.rgbSerialization, k->Logon.UserName) == L"varun@example.com", "user name packed");
        CHECK(FromOffset(ser.rgbSerialization, k->Logon.LogonDomainName) == L"MicrosoftAccount", "domain packed");
        std::wstring pw = FromOffset(ser.rgbSerialization, k->Logon.Password);
        CHECK(!pw.empty(), "password packed (%u chars, protected)", (unsigned)pw.size());
        CHECK((ULONG_PTR)k->Logon.Password.Buffer + k->Logon.Password.Length <= ser.cbSerialization, "offsets inside the buffer");
        SecureZeroMemory(ser.rgbSerialization, ser.cbSerialization);
        CoTaskMemFree(ser.rgbSerialization);
    }
    hr = cred->GetSerialization(&resp, &ser, &text, &icon);
    CHECK(resp == CPGSR_NO_CREDENTIAL_NOT_FINISHED, "secret is single-use");
    if (text) CoTaskMemFree(text);
    cred->SetDeselected();
    cred->UnAdvise();
    WaitForSingleObject(svc, 3000);

    printf("No service running\n");
    {
        FakeCredEvents ce2;
        cred->Advise(&ce2);
        cred->CommandLinkClicked(3);
        Pump(6000, nullptr);
        bool told = false;
        for (auto& s : ce2.statuses) { printf("       status: %ls\n", s.c_str()); if (s.find(L"password") != std::wstring::npos) told = true; }
        CHECK(told, "falls back to telling the user to use the password");
        cred->SetDeselected();
        cred->UnAdvise();
    }

    cred2->Release(); cred->Release(); setUsers->Release(); cp->UnAdvise(); cp->Release();

    printf("Kill switch\n");
    DWORD one = 1;
    RegSetValueExW(key, L"DisableTile", 0, REG_DWORD, (const BYTE*)&one, sizeof(one));
    ICredentialProvider* cp2 = nullptr;
    factory->CreateInstance(nullptr, IID_ICredentialProvider, (void**)&cp2);
    CHECK(cp2->SetUsageScenario(CPUS_LOGON, 0) == E_NOTIMPL, "DisableTile=1 hides the tile");
    cp2->Release();
    RegDeleteValueW(key, L"DisableTile");
    RegDeleteValueW(key, L"EnrolledSid");
    RegCloseKey(key);
    factory->Release();

    auto canUnload = (HRESULT(STDAPICALLTYPE*)())GetProcAddress(dll, "DllCanUnloadNow");
    CHECK(canUnload && canUnload() == S_OK, "DLL can unload (no leaked objects)");
    printf(g_failures ? "\n%d check(s) FAILED\n" : "\nAll checks passed\n", g_failures);
    return g_failures ? 1 : 0;
}
