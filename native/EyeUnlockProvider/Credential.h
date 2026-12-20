#pragma once
#include "Common.h"

class Provider;

// The "Eye unlock" sign-in option for the enrolled user. When selected it asks the service to check the
// camera; when the service answers with a match, it hands Windows the saved credential and asks LogonUI
// to sign in. It never stops the password, PIN or any other option from being used.
class Credential : public ICredentialProviderCredential2
{
public:
    Credential(Provider* provider, CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus, const std::wstring& sid);

    // IUnknown
    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_ref); }
    IFACEMETHODIMP_(ULONG) Release() override
    {
        LONG r = InterlockedDecrement(&_ref);
        if (r == 0) delete this;
        return r;
    }
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override;

    // ICredentialProviderCredential
    IFACEMETHODIMP Advise(ICredentialProviderCredentialEvents* pcpce) override;
    IFACEMETHODIMP UnAdvise() override;
    IFACEMETHODIMP SetSelected(BOOL* pbAutoLogon) override;
    IFACEMETHODIMP SetDeselected() override;
    IFACEMETHODIMP GetFieldState(DWORD dwFieldID, CREDENTIAL_PROVIDER_FIELD_STATE* pcpfs, CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* pcpfis) override;
    IFACEMETHODIMP GetStringValue(DWORD dwFieldID, PWSTR* ppwsz) override;
    IFACEMETHODIMP GetBitmapValue(DWORD dwFieldID, HBITMAP* phbmp) override;
    IFACEMETHODIMP GetCheckboxValue(DWORD, BOOL*, PWSTR*) override { return E_INVALIDARG; }
    IFACEMETHODIMP GetSubmitButtonValue(DWORD, DWORD*) override { return E_INVALIDARG; }
    IFACEMETHODIMP GetComboBoxValueCount(DWORD, DWORD*, DWORD*) override { return E_INVALIDARG; }
    IFACEMETHODIMP GetComboBoxValueAt(DWORD, DWORD, PWSTR*) override { return E_INVALIDARG; }
    IFACEMETHODIMP SetStringValue(DWORD, PCWSTR) override { return E_INVALIDARG; }
    IFACEMETHODIMP SetCheckboxValue(DWORD, BOOL) override { return E_INVALIDARG; }
    IFACEMETHODIMP SetComboBoxSelectedValue(DWORD, DWORD) override { return E_INVALIDARG; }
    IFACEMETHODIMP CommandLinkClicked(DWORD dwFieldID) override;
    IFACEMETHODIMP GetSerialization(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
        CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs, PWSTR* ppwszOptionalStatusText,
        CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon) override;
    IFACEMETHODIMP ReportResult(NTSTATUS ntsStatus, NTSTATUS ntsSubstatus, PWSTR* ppwszOptionalStatusText,
        CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon) override;

    // ICredentialProviderCredential2
    IFACEMETHODIMP GetUserSid(PWSTR* ppszSid) override;

    bool IsReady();
    void Shutdown();

private:
    virtual ~Credential();
    void StartScan();
    void StopScan();
    void SetStatus(const std::wstring& text);
    void PostStatus(const std::wstring& text);
    void ClearSecrets();
    static DWORD WINAPI ScanThreadProc(LPVOID param);
    void ScanThread();
    static LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam);

    LONG _ref = 1;
    Provider* _provider;
    CREDENTIAL_PROVIDER_USAGE_SCENARIO _cpus;
    std::wstring _sid;
    ICredentialProviderCredentialEvents* _events = nullptr;
    HWND _hwnd = nullptr;
    HBITMAP _bitmap = nullptr;
    std::wstring _status;

    CRITICAL_SECTION _lock;
    bool _ready = false;
    std::wstring _user, _domain, _password;

    HANDLE _thread = nullptr;
    volatile LONG _cancel = 0;
    volatile LONG _scanning = 0;
};
