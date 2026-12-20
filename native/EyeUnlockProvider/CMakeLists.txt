# Builds EyeUnlockProvider.dll, the Windows sign-in screen tile.
#   Windows (Visual Studio 2022):  cmake -S . -B build -A x64 && cmake --build build --config Release
#   Linux cross-compile (MinGW):   cmake -S . -B build-mingw -DCMAKE_TOOLCHAIN_FILE=mingw-toolchain.cmake && cmake --build build-mingw
cmake_minimum_required(VERSION 3.16)
project(EyeUnlockProvider CXX)
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_library(EyeUnlockProvider SHARED
    Dll.cpp Provider.cpp Credential.cpp PipeClient.cpp Helpers.cpp EyeUnlockProvider.def)
target_compile_definitions(EyeUnlockProvider PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN _WIN32_WINNT=0x0A00 NTDDI_VERSION=0x0A000000)
target_link_libraries(EyeUnlockProvider PRIVATE secur32 crypt32 credui advapi32 shlwapi ole32 user32 gdi32 uuid)
set_target_properties(EyeUnlockProvider PROPERTIES PREFIX "" OUTPUT_NAME "EyeUnlockProvider")

if(MSVC)
    target_compile_options(EyeUnlockProvider PRIVATE /W4 /permissive- /guard:cf /sdl)
    target_link_options(EyeUnlockProvider PRIVATE /guard:cf /DYNAMICBASE /NXCOMPAT)
    # static CRT, so LogonUI doesn't depend on a Visual C++ runtime being installed
    set_property(TARGET EyeUnlockProvider PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded")
else()
    target_compile_options(EyeUnlockProvider PRIVATE -Wall -Wextra -Wno-unused-parameter -O2)
    target_link_options(EyeUnlockProvider PRIVATE -static -static-libgcc -static-libstdc++ -s -Wl,--kill-at)
endif()
