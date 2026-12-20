#include "Provider.h"
#include "Credential.h"

const CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR g_FieldDescriptors[FID_NUM_FIELDS] =
{
    { FID_TILE_IMAGE, CPFT_TILE_IMAGE, const_cast<PWSTR>(L"Image"), EU_CPFG_CREDENTIAL_PROVIDER_LOGO },
    { FID_LABEL, CPFT_LARGE_TEXT, const_cast<PWSTR>(L"Eye unlock"), EU_CPFG_CREDENTIAL_PROVIDER_LABEL },
    { FID_STATUS, CPFT_SMALL_TEXT, const_cast<PWSTR>(L"Status"), GUID_NULL },
    { FID_RETRY, CPFT_COMMAND_LINK, const_cast<PWSTR>(L"Try again"), GUID_NULL },
};

const FIELD_STATE_PAIR g_FieldStates[FID_NUM_FIELDS] =
{
    { CPFS_DISPLAY_IN_BOTH, CPFIS_NONE },
    { CPFS_DISPLAY_IN_BOTH, CPFIS_NONE },
    { CPFS_DISPLAY_IN_SELECTED_TILE, CPFIS_NONE },
    { CPFS_DISPLAY_IN_SELECTED_TILE, CPFIS_NONE },
};

Provider::Provider() { DllAddRef(); }

Provider::~Provider()
{
    ReleaseCredential();
    if (_events) { _events->Release(); _events = nullptr; }
    DllRelease();
}

IFACEMETHODIMP Provider::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (riid == IID_IUnknown || riid == IID_ICredentialProvider) *ppv = static_cast<ICredentialProvider*>(this);
    else if (riid == IID_ICredentialProviderSetUserArray) *ppv = static_cast<ICredentialProviderSetUserArray*>(this);
    else return E_NOINTERFACE;
    AddRef();
    return S_OK;
}

IFACEMETHODIMP Provider::SetUsageScenario(CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus, DWORD)
{
    if (IsDisabledByAdmin())
    {
        Log(L"Disabled by kill switch; not showing the tile.");
        return E_NOTIMPL;
    }
    switch (cpus)
    {
    case CPUS_LOGON:
    case CPUS_UNLOCK_WORKSTATION:
        _cpus = cpus;
        return S_OK;
    default:
        return E_NOTIMPL; // not used for UAC prompts, password change or remote desktop
    }
}

IFACEMETHODIMP Provider::Advise(ICredentialProviderEvents* pcpe, UINT_PTR upAdviseContext)
{
    if (_events) _events->Release();
    _events = pcpe;
    if (_events) _events->AddRef();
    _adviseContext = upAdviseContext;
    return S_OK;
}

IFACEMETHODIMP Provider::UnAdvise()
{
    if (_events) { _events->Release(); _events = nullptr; }
    _adviseContext = 0;
    return S_OK;
}

IFACEMETHODIMP Provider::GetFieldDescriptorCount(DWORD* pdwCount)
{
    *pdwCount = FID_NUM_FIELDS;
    return S_OK;
}

IFACEMETHODIMP Provider::GetFieldDescriptorAt(DWORD dwIndex, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** ppcpfd)
{
    if (dwIndex >= FID_NUM_FIELDS || !ppcpfd) return E_INVALIDARG;
    return FieldDescriptorCoAllocCopy(g_FieldDescriptors[dwIndex], ppcpfd);
}

IFACEMETHODIMP Provider::GetCredentialCount(DWORD* pdwCount, DWORD* pdwDefault, BOOL* pbAutoLogonWithDefault)
{
    *pdwCount = _credential ? 1 : 0;
    *pdwDefault = CREDENTIAL_PROVIDER_NO_DEFAULT;
    *pbAutoLogonWithDefault = FALSE;
    if (_credential && _credential->IsReady())
    {
        // the face matched: ask LogonUI to pick this credential and call GetSerialization now
        *pdwDefault = 0;
        *pbAutoLogonWithDefault = TRUE;
    }
    return S_OK;
}

IFACEMETHODIMP Provider::GetCredentialAt(DWORD dwIndex, ICredentialProviderCredential** ppcpc)
{
    if (!ppcpc) return E_POINTER;
    *ppcpc = nullptr;
    if (dwIndex != 0 || !_credential) return E_INVALIDARG;
    return _credential->QueryInterface(IID_ICredentialProviderCredential, reinterpret_cast<void**>(ppcpc));
}

// Shows the option only under the user who enrolled (HKLM\SOFTWARE\EyeUnlock\EnrolledSid, written by the service).
IFACEMETHODIMP Provider::SetUserArray(ICredentialProviderUserArray* users)
{
    ReleaseCredential();
    wchar_t enrolled[256] = {};
    DWORD cb = sizeof(enrolled);
    if (RegGetValueW(HKEY_LOCAL_MACHINE, EYEUNLOCK_REG_KEY, L"EnrolledSid", RRF_RT_REG_SZ, nullptr, enrolled, &cb) != ERROR_SUCCESS || !enrolled[0])
    {
        Log(L"No enrolled user yet; no tile.");
        return S_OK;
    }
    DWORD count = 0;
    if (!users || FAILED(users->GetCount(&count))) return S_OK;
    for (DWORD i = 0; i < count; i++)
    {
        ICredentialProviderUser* user = nullptr;
        if (FAILED(users->GetAt(i, &user)) || !user) continue;
        PWSTR sid = nullptr;
        if (SUCCEEDED(user->GetSid(&sid)) && sid)
        {
            if (_wcsicmp(sid, enrolled) == 0)
                _credential = new (std::nothrow) Credential(this, _cpus, sid);
            CoTaskMemFree(sid);
        }
        user->Release();
        if (_credential) break;
    }
    Log(_credential ? L"Tile created for the enrolled user (scenario %d)." : L"Enrolled user isn't in this sign-in screen's list.", (int)_cpus);
    return S_OK;
}

void Provider::OnCredentialReady()
{
    if (_events) _events->CredentialsChanged(_adviseContext);
}

void Provider::ReleaseCredential()
{
    if (_credential)
    {
        _credential->Shutdown();
        _credential->Release();
        _credential = nullptr;
    }
}
