#include "Credential.h"
#include "Provider.h"
#include "PipeClient.h"

namespace
{
    const UINT WM_EU_STATUS = WM_APP + 1;   // lParam: heap wchar_t* (freed by the window)
    const UINT WM_EU_READY = WM_APP + 2;
    const wchar_t* const kWindowClass = L"EyeUnlockCredentialWindow";

    std::wstring Hex(ULONG v) { wchar_t b[16]; StringCchPrintfW(b, 16, L"%08lX", v); return b; }
}

Credential::Credential(Provider* provider, CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus, const std::wstring& sid)
    : _provider(provider), _cpus(cpus), _sid(sid)
{
    DllAddRef();
    InitializeCriticalSection(&_lock);
    _status = L"Select this option and look at the camera.";
}

Credential::~Credential()
{
    Shutdown();
    if (_bitmap) DeleteObject(_bitmap);
    DeleteCriticalSection(&_lock);
    DllRelease();
}

IFACEMETHODIMP Credential::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (riid == IID_IUnknown || riid == IID_ICredentialProviderCredential || riid == IID_ICredentialProviderCredential2)
        *ppv = static_cast<ICredentialProviderCredential2*>(this);
    else return E_NOINTERFACE;
    AddRef();
    return S_OK;
}

// Called on LogonUI's UI thread. We create a message-only window here so the scanning thread can hand
// results back to this thread: the events interfaces are only called from the UI thread.
IFACEMETHODIMP Credential::Advise(ICredentialProviderCredentialEvents* pcpce)
{
    if (_events) _events->Release();
    _events = pcpce;
    if (_events) _events->AddRef();
    if (!_hwnd)
    {
        WNDCLASSW wc = {};
        wc.lpfnWndProc = WndProc;
        wc.hInstance = g_hinst;
        wc.lpszClassName = kWindowClass;
        RegisterClassW(&wc); // fails harmlessly if already registered
        _hwnd = CreateWindowExW(0, kWindowClass, L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, g_hinst, nullptr);
        if (_hwnd) SetWindowLongPtrW(_hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(this));
        else Log(L"Could not create the message window (%lu).", GetLastError());
    }
    return S_OK;
}

IFACEMETHODIMP Credential::UnAdvise()
{
    StopScan();
    if (_hwnd)
    {
        SetWindowLongPtrW(_hwnd, GWLP_USERDATA, 0);
        DestroyWindow(_hwnd);
        _hwnd = nullptr;
        UnregisterClassW(kWindowClass, g_hinst);
    }
    if (_events) { _events->Release(); _events = nullptr; }
    return S_OK;
}

void Credential::Shutdown()
{
    StopScan();
    if (_hwnd)
    {
        SetWindowLongPtrW(_hwnd, GWLP_USERDATA, 0);
        DestroyWindow(_hwnd);
        _hwnd = nullptr;
        UnregisterClassW(kWindowClass, g_hinst);
    }
    if (_events) { _events->Release(); _events = nullptr; }
    ClearSecrets();
}

LRESULT CALLBACK Credential::WndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    auto* self = reinterpret_cast<Credential*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    if (msg == WM_EU_STATUS)
    {
        auto* text = reinterpret_cast<wchar_t*>(lParam);
        if (self && text) self->SetStatus(text);
        delete[] text;
        return 0;
    }
    if (msg == WM_EU_READY)
    {
        if (self && self->IsReady() && self->_provider) self->_provider->OnCredentialReady();
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

void Credential::SetStatus(const std::wstring& text)
{
    _status = text;
    if (_events) _events->SetFieldString(this, FID_STATUS, _status.c_str());
}

void Credential::PostStatus(const std::wstring& text)
{
    if (!_hwnd) return;
    auto* copy = new (std::nothrow) wchar_t[text.size() + 1];
    if (!copy) return;
    StringCchCopyW(copy, text.size() + 1, text.c_str());
    if (!PostMessageW(_hwnd, WM_EU_STATUS, 0, reinterpret_cast<LPARAM>(copy))) delete[] copy;
}

IFACEMETHODIMP Credential::SetSelected(BOOL* pbAutoLogon)
{
    *pbAutoLogon = IsReady() ? TRUE : FALSE;
    if (!IsReady()) StartScan();
    return S_OK;
}

IFACEMETHODIMP Credential::SetDeselected()
{
    StopScan();
    ClearSecrets();
    SetStatus(L"Select this option and look at the camera.");
    return S_OK;
}

IFACEMETHODIMP Credential::GetFieldState(DWORD dwFieldID, CREDENTIAL_PROVIDER_FIELD_STATE* pcpfs, CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* pcpfis)
{
    if (dwFieldID >= FID_NUM_FIELDS || !pcpfs || !pcpfis) return E_INVALIDARG;
    *pcpfs = g_FieldStates[dwFieldID].cpfs;
    *pcpfis = g_FieldStates[dwFieldID].cpfis;
    return S_OK;
}

IFACEMETHODIMP Credential::GetStringValue(DWORD dwFieldID, PWSTR* ppwsz)
{
    if (!ppwsz) return E_POINTER;
    *ppwsz = nullptr;
    switch (dwFieldID)
    {
    case FID_LABEL: return SHStrDupW(L"Eye unlock", ppwsz);
    case FID_STATUS: return SHStrDupW(_status.c_str(), ppwsz);
    case FID_RETRY: return SHStrDupW(L"Try again", ppwsz);
    default: return E_INVALIDARG;
    }
}

IFACEMETHODIMP Credential::GetBitmapValue(DWORD dwFieldID, HBITMAP* phbmp)
{
    if (dwFieldID != FID_TILE_IMAGE || !phbmp) return E_INVALIDARG;
    if (!_bitmap) _bitmap = CreateTileBitmap();
    if (!_bitmap) return E_FAIL;
    // LogonUI takes ownership of the bitmap it receives, so hand out a copy.
    *phbmp = static_cast<HBITMAP>(CopyImage(_bitmap, IMAGE_BITMAP, 0, 0, LR_CREATEDIBSECTION));
    return *phbmp ? S_OK : E_FAIL;
}

IFACEMETHODIMP Credential::CommandLinkClicked(DWORD dwFieldID)
{
    if (dwFieldID != FID_RETRY) return E_INVALIDARG;
    ClearSecrets();
    StartScan();
    return S_OK;
}

IFACEMETHODIMP Credential::GetUserSid(PWSTR* ppszSid)
{
    if (!ppszSid) return E_POINTER;
    return SHStrDupW(_sid.c_str(), ppszSid);
}

bool Credential::IsReady()
{
    EnterCriticalSection(&_lock);
    bool r = _ready;
    LeaveCriticalSection(&_lock);
    return r;
}

void Credential::ClearSecrets()
{
    EnterCriticalSection(&_lock);
    _ready = false;
    SecureClear(_password);
    _user.clear();
    _domain.clear();
    LeaveCriticalSection(&_lock);
}

IFACEMETHODIMP Credential::GetSerialization(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
    CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs, PWSTR* ppwszOptionalStatusText,
    CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon)
{
    *pcpgsr = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
    *ppwszOptionalStatusText = nullptr;
    *pcpsiOptionalStatusIcon = CPSI_NONE;
    ZeroMemory(pcpcs, sizeof(*pcpcs));

    EnterCriticalSection(&_lock);
    bool ready = _ready;
    std::wstring user = _user, domain = _domain, password = _password;
    // one use only: whatever happens next, the secret is gone from memory
    _ready = false;
    SecureClear(_password);
    LeaveCriticalSection(&_lock);

    if (!ready)
    {
        StartScan();
        return S_OK;
    }

    ULONG authPackage = 0;
    HRESULT hr = RetrieveNegotiateAuthPackage(&authPackage);
    if (SUCCEEDED(hr))
        hr = BuildKerbLogonSerialization(_cpus, domain, user, password, &pcpcs->rgbSerialization, &pcpcs->cbSerialization);
    SecureClear(password);
    if (FAILED(hr))
    {
        Log(L"Could not build the sign-in request: 0x%08lX", (ULONG)hr);
        SHStrDupW(L"Eye unlock couldn't prepare the sign-in. Use your password or PIN.", ppwszOptionalStatusText);
        *pcpsiOptionalStatusIcon = CPSI_ERROR;
        *pcpgsr = CPGSR_NO_CREDENTIAL_FINISHED;
        return S_OK;
    }
    pcpcs->ulAuthenticationPackage = authPackage;
    pcpcs->clsidCredentialProvider = CLSID_EyeUnlockProvider;
    *pcpgsr = CPGSR_RETURN_CREDENTIAL_FINISHED;
    Log(L"Handed the sign-in to Windows for %s\\%s.", domain.c_str(), user.c_str());
    return S_OK;
}

// Windows tells us whether the sign-in worked. If the saved password was refused, tell the service so it
// stops using it (no repeated bad attempts that could lock the account).
IFACEMETHODIMP Credential::ReportResult(NTSTATUS ntsStatus, NTSTATUS ntsSubstatus, PWSTR* ppwszOptionalStatusText,
    CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon)
{
    *ppwszOptionalStatusText = nullptr;
    *pcpsiOptionalStatusIcon = CPSI_NONE;
    if (ntsStatus == 0) return S_OK;
    Log(L"Windows refused the sign-in: status 0x%08lX, substatus 0x%08lX", (ULONG)ntsStatus, (ULONG)ntsSubstatus);
    PipeClient pipe;
    std::wstring err;
    if (pipe.Connect(1000, err))
    {
        ULONG code = (ULONG)ntsStatus;
        if (code == 0xC000006D && ntsSubstatus != 0) code = (ULONG)ntsSubstatus; // logon failure: the substatus says why
        std::wstring line = L"RESULT " + Hex(code) + L"\n";
        std::string a(line.begin(), line.end());
        pipe.WriteLine(a.c_str());
    }
    SetStatus(L"Windows didn't accept the saved password. Sign in with your password, then update it in Eye Unlock Setup.");
    return S_OK;
}

void Credential::StartScan()
{
    if (InterlockedCompareExchange(&_scanning, 1, 0) != 0) return; // already scanning
    if (_thread) { WaitForSingleObject(_thread, 2000); CloseHandle(_thread); _thread = nullptr; }
    InterlockedExchange(&_cancel, 0);
    AddRef(); // the thread holds a reference
    _thread = CreateThread(nullptr, 0, ScanThreadProc, this, 0, nullptr);
    if (!_thread)
    {
        InterlockedExchange(&_scanning, 0);
        Release();
        SetStatus(L"Eye unlock couldn't start. Use your password or PIN.");
    }
}

void Credential::StopScan()
{
    InterlockedExchange(&_cancel, 1);
    if (_thread && GetThreadId(_thread) == GetCurrentThreadId()) return; // never wait for ourselves
    if (_thread)
    {
        CancelSynchronousIo(_thread);
        if (WaitForSingleObject(_thread, 3000) == WAIT_TIMEOUT) Log(L"Scan thread didn't stop in time.");
        CloseHandle(_thread);
        _thread = nullptr;
    }
}

DWORD WINAPI Credential::ScanThreadProc(LPVOID param)
{
    auto* self = static_cast<Credential*>(param);
    self->ScanThread();
    InterlockedExchange(&self->_scanning, 0);
    self->Release();
    return 0;
}

void Credential::ScanThread()
{
    PipeClient pipe;
    std::wstring err;
    PostStatus(L"Starting the camera...");
    if (!pipe.Connect(3000, err))
    {
        PostStatus(err + L" Use your password or PIN.");
        Log(L"Connect failed: %s", err.c_str());
        return;
    }
    if (!pipe.WriteLine("AUTH\n")) { PostStatus(L"Eye unlock service didn't answer. Use your password or PIN."); return; }

    std::string line;
    while (!_cancel && pipe.ReadLine(line))
    {
        size_t sp = line.find(' ');
        std::string cmd = line.substr(0, sp);
        std::string rest = sp == std::string::npos ? "" : line.substr(sp + 1);
        if (cmd == "STATUS")
        {
            std::wstring text;
            if (DecodeB64(rest, text)) PostStatus(text);
        }
        else if (cmd == "OK")
        {
            size_t a = rest.find(' '), b = rest.find(' ', a == std::string::npos ? a : a + 1);
            std::wstring user, domain, password;
            bool ok = a != std::string::npos && b != std::string::npos
                && DecodeB64(rest.substr(0, a), user)
                && DecodeB64(rest.substr(a + 1, b - a - 1), domain)
                && DecodeB64(rest.substr(b + 1), password);
            SecureZeroMemory(&line[0], line.size());
            SecureZeroMemory(&rest[0], rest.size());
            if (!ok || user.empty()) { SecureClear(password); PostStatus(L"Eye unlock got a bad answer. Use your password or PIN."); return; }
            if (_cancel) { SecureClear(password); return; }
            EnterCriticalSection(&_lock);
            _user = user; _domain = domain; _password = password; _ready = true;
            LeaveCriticalSection(&_lock);
            SecureClear(password);
            PostStatus(L"Recognised. Signing in...");
            if (_hwnd) PostMessageW(_hwnd, WM_EU_READY, 0, 0);
            return;
        }
        else if (cmd == "FAIL")
        {
            std::wstring text;
            PostStatus(DecodeB64(rest, text) ? text : L"Not recognised. Use your password or PIN.");
            return;
        }
    }
    if (!_cancel) PostStatus(L"Eye unlock stopped. Select Try again, or use your password or PIN.");
}
