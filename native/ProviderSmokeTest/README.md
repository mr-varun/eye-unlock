# Sign-in tile self-test

Checks `EyeUnlockProvider.dll` without touching the real sign-in screen: it loads the DLL the way LogonUI does,
plays a fake Eye Unlock service, and checks the tile asks for a face check, shows status on the right thread,
packs the sign-in correctly, hides itself for other users, and obeys the kill switch.

Because the tile only trusts a pipe owned by `EyeUnlock.Service.exe` in its own folder, the test program is
named `EyeUnlock.Service.exe` and must sit next to a copy of the DLL. The prebuilt copy is in
`tools\tile-self-test\` in the zip. Run it from an administrator Command Prompt **while the real Eye Unlock
service is stopped** (`net stop EyeUnlockSvc`), ideally in your test VM:

    cd tools\tile-self-test
    EyeUnlock.Service.exe

It writes and then removes `HKLM\SOFTWARE\EyeUnlock\EnrolledSid`, so run it before you enrol, or enrol
again afterwards. Build it yourself with Visual Studio's Developer Command Prompt:

    cl /EHsc /std:c++17 /DUNICODE /D_UNICODE SmokeTest.cpp /Fe:EyeUnlock.Service.exe ole32.lib uuid.lib crypt32.lib advapi32.lib user32.lib gdi32.lib
