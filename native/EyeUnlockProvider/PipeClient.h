#pragma once
#include "Common.h"

// Talks to EyeUnlock.Service over its provider pipe. One instance per request; not thread-safe.
class PipeClient
{
public:
    PipeClient() = default;
    ~PipeClient() { Close(); }
    PipeClient(const PipeClient&) = delete;
    PipeClient& operator=(const PipeClient&) = delete;

    // Connects and checks that the pipe really belongs to the service exe next to this DLL.
    bool Connect(DWORD timeoutMs, std::wstring& error);
    bool WriteLine(const char* line);
    // Reads one line without the "\n". Returns false on error, closed pipe or cancellation.
    bool ReadLine(std::string& line);
    void Close();

private:
    HANDLE _pipe = INVALID_HANDLE_VALUE;
    std::string _buffer;
};

std::wstring Utf8ToWide(const std::string& s);
// Decodes Base64 of UTF-8 into UTF-16. Returns false if the input is not valid Base64.
bool DecodeB64(const std::string& b64, std::wstring& out);
