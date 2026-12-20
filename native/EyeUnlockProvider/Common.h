// Eye Unlock credential provider - shared definitions.
#pragma once
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef SECURITY_WIN32
#define SECURITY_WIN32
#endif
#include <windows.h>
#include <unknwn.h>
#include <credentialprovider.h>
#include <ntsecapi.h>
#include <security.h>
#include <wincred.h>
#include <shlwapi.h>
#include <strsafe.h>
#include <string>
#include <new>

// {68CBE292-8721-45FA-852C-3B2A9B821F27}  Must match scripts\install.ps1 and scripts\disable-tile.cmd.
static const CLSID CLSID_EyeUnlockProvider =
    { 0x68cbe292, 0x8721, 0x45fa, { 0x85, 0x2c, 0x3b, 0x2a, 0x9b, 0x82, 0x1f, 0x27 } };
#define EYEUNLOCK_CLSID_STRING L"{68CBE292-8721-45FA-852C-3B2A9B821F27}"

// Field type GUIDs from the Windows SDK (shlguid.h); redefined here so MinGW builds too.
static const GUID EU_CPFG_CREDENTIAL_PROVIDER_LOGO =
    { 0x2d837775, 0xf6cd, 0x464e, { 0xa7, 0x45, 0x48, 0x2f, 0xd0, 0xb4, 0x74, 0x93 } };
static const GUID EU_CPFG_CREDENTIAL_PROVIDER_LABEL =
    { 0x286bbff3, 0xbad4, 0x438f, { 0xb0, 0x07, 0x79, 0xb7, 0x26, 0x7c, 0x3d, 0x48 } };

#define EYEUNLOCK_REG_KEY L"SOFTWARE\\EyeUnlock"
#define EYEUNLOCK_PIPE L"\\\\.\\pipe\\EyeUnlock.Provider"
#define EYEUNLOCK_SERVICE_EXE L"EyeUnlock.Service.exe"
#define EYEUNLOCK_KILL_FILE L"EyeUnlock.disable"

enum FIELD_ID
{
    FID_TILE_IMAGE = 0,
    FID_LABEL = 1,
    FID_STATUS = 2,
    FID_RETRY = 3,
    FID_NUM_FIELDS = 4,
};

struct FIELD_STATE_PAIR
{
    CREDENTIAL_PROVIDER_FIELD_STATE cpfs;
    CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE cpfis;
};

extern HINSTANCE g_hinst;
void DllAddRef();
void DllRelease();

// Helpers.cpp
HRESULT FieldDescriptorCoAllocCopy(const CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR& src, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** dst);
HRESULT RetrieveNegotiateAuthPackage(ULONG* pulAuthPackage);
HRESULT BuildKerbLogonSerialization(CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus, const std::wstring& domain,
    const std::wstring& user, const std::wstring& password, BYTE** ppb, DWORD* pcb);
std::wstring ModuleDirectory();
bool IsDisabledByAdmin();
void Log(const wchar_t* fmt, ...);
HBITMAP CreateTileBitmap();
void SecureClear(std::wstring& s);
