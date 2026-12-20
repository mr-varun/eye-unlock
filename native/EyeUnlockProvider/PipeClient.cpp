#include "PipeClient.h"
#include <wincrypt.h>

bool PipeClient::Connect(DWORD timeoutMs, std::wstring& error)
{
    if (!WaitNamedPipeW(EYEUNLOCK_PIPE, timeoutMs))
    {
        error = L"Eye unlock service isn't running.";
        return false;
    }
    // SECURITY_IDENTIFICATION: whatever owns the pipe can't act as SYSTEM with our token.
    _pipe = CreateFileW(EYEUNLOCK_PIPE, GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
        SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr);
    if (_pipe == INVALID_HANDLE_VALUE)
    {
        error = L"Couldn't connect to the eye unlock service.";
        return false;
    }

    // Make sure the other end is our own service, not something that grabbed the pipe name first.
    ULONG serverPid = 0;
    bool trusted = false;
    if (GetNamedPipeServerProcessId(_pipe, &serverPid))
    {
        HANDLE proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, serverPid);
        if (proc)
        {
            wchar_t image[MAX_PATH] = {};
            DWORD cch = MAX_PATH;
            if (QueryFullProcessImageNameW(proc, 0, image, &cch))
            {
                std::wstring expected = ModuleDirectory() + L"\\" + EYEUNLOCK_SERVICE_EXE;
                trusted = CompareStringOrdinal(image, -1, expected.c_str(), -1, TRUE) == CSTR_EQUAL;
                if (!trusted) Log(L"Pipe server is %s, expected %s", image, expected.c_str());
            }
            CloseHandle(proc);
        }
    }
    if (!trusted)
    {
        Close();
        error = L"Eye unlock service couldn't be verified.";
        return false;
    }
    DWORD mode = PIPE_READMODE_BYTE;
    SetNamedPipeHandleState(_pipe, &mode, nullptr, nullptr);
    return true;
}

bool PipeClient::WriteLine(const char* line)
{
    if (_pipe == INVALID_HANDLE_VALUE) return false;
    DWORD len = (DWORD)strlen(line), written = 0;
    return WriteFile(_pipe, line, len, &written, nullptr) && written == len;
}

bool PipeClient::ReadLine(std::string& line)
{
    line.clear();
    while (true)
    {
        size_t nl = _buffer.find('\n');
        if (nl != std::string::npos)
        {
            line = _buffer.substr(0, nl);
            _buffer.erase(0, nl + 1);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            return true;
        }
        if (_buffer.size() > 16384) return false;
        char chunk[512];
        DWORD read = 0;
        if (_pipe == INVALID_HANDLE_VALUE || !ReadFile(_pipe, chunk, sizeof(chunk), &read, nullptr) || read == 0)
            return false;
        _buffer.append(chunk, read);
    }
}

void PipeClient::Close()
{
    if (_pipe != INVALID_HANDLE_VALUE) { CloseHandle(_pipe); _pipe = INVALID_HANDLE_VALUE; }
    if (!_buffer.empty()) SecureZeroMemory(&_buffer[0], _buffer.size());
    _buffer.clear();
}

std::wstring Utf8ToWide(const std::string& s)
{
    if (s.empty()) return L"";
    int n = MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), nullptr, 0);
    if (n <= 0) return L"";
    std::wstring w(n, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), &w[0], n);
    return w;
}

bool DecodeB64(const std::string& b64, std::wstring& out)
{
    out.clear();
    if (b64.empty()) return true;
    DWORD cb = 0;
    if (!CryptStringToBinaryA(b64.c_str(), (DWORD)b64.size(), CRYPT_STRING_BASE64, nullptr, &cb, nullptr, nullptr)) return false;
    std::string bytes(cb, '\0');
    if (!CryptStringToBinaryA(b64.c_str(), (DWORD)b64.size(), CRYPT_STRING_BASE64, (BYTE*)&bytes[0], &cb, nullptr, nullptr)) return false;
    bytes.resize(cb);
    out = Utf8ToWide(bytes);
    SecureZeroMemory(&bytes[0], bytes.size());
    return true;
}
