# Eye Unlock: webcam face and eye sign-in for Windows (C#)

Adds an **Eye unlock** option to the Windows sign-in and lock screen. Look at your normal webcam,
blink, and Windows signs you in. A small tray app can also lock the PC when you walk away.

> **Read this first**
> - **Test in a Windows virtual machine with a snapshot before your real PC.** The sign-in screen is the one
>   place where a bug can stop you getting in. See [RECOVERY.md](RECOVERY.md) and get your BitLocker recovery
>   key before testing on real hardware.
> - **It is less secure than a good password, and less secure than Windows Hello with an infrared camera.**
>   Details below. Use it for convenience on a PC at home, not to protect anything valuable.
> - Your password and PIN options **always stay**. Eye Unlock never hides or replaces them.

## What it is, honestly

A real iris scanner needs an infrared camera. With a normal webcam, Eye Unlock matches your **face and the
appearance of your eye regions**, and checks for a **blink** so a printed photo doesn't work.

| It does | It doesn't |
|---|---|
| Recognise your face with a neural network (OpenFace, or the stronger SFace if you add it) | Read your iris pattern (a webcam can't) |
| Compare the texture of both eye regions as a second check | Resist a good video of you played on a phone or monitor |
| Require a blink by default, which stops a printed or on-screen still photo | Resist an identical twin or a very close look-alike |
| Pause itself after 5 unrecognised faces, and after Windows refuses the saved password | Work in the dark (a webcam needs light on your face) |
| Keep everything on this PC, encrypted, never online | Replace Windows Hello: if your PC has an IR camera, use Hello |

**Measured here:** on test photos the default OpenFace model put the same photo under different lighting,
blur and rotation at a distance of 0.05-0.14 (limit 0.50), and different people at 0.74 or more. But two
*different photos* of the same person scored 0.79-1.16, so it would not have matched them. With one camera,
one room and 12 enrolment samples it should do much better, but that is what the **Test** tab is for.
For noticeably better recognition, run `scripts\get-sface.ps1` to add OpenCV's SFace model, then enrol again.

## How it fits together

```
 Sign-in / lock screen (LogonUI.exe, runs as SYSTEM)
   └─ EyeUnlockProvider.dll   native C++ credential provider: the "Eye unlock" tile
        │  named pipe, SYSTEM only; the tile checks the pipe belongs to EyeUnlock.Service.exe,
        │  the service checks the caller is LogonUI.exe
   EyeUnlock.Service.exe      C# Windows service (LocalSystem): camera check, face template, saved password
        │  admin pipe (Administrators)          user pipe (signed-in users; answers only the enrolled user)
   EyeUnlock.Setup.exe        enrol, test, save password, settings
   EyeUnlock.Tray.exe         walk-away lock
   EyeUnlock.Core.dll         cross-platform engine: detection, landmarks, embeddings, matching, liveness
```

**Why the tile is C++ and the rest is C#.** A credential provider is a COM DLL loaded *inside* LogonUI. A C# provider
would load the .NET runtime into LogonUI, where a version clash or an exception can take down the whole sign-in
screen. So the tile is a small native DLL (about 1,100 lines of C++) that only shows the tile and relays to the service.
All the camera and face work runs in the C# service, where a crash only means "use your password".

**What's stored, and where.** `C:\ProgramData\EyeUnlock` (SYSTEM and Administrators only):
- `template.bin`: 12 samples of numbers describing your face and eyes. No photos are ever saved.
- `credential.bin`: your Windows user name and password, checked with Windows when you save it.
- Both are encrypted with Windows DPAPI under the SYSTEM account, so only the service can decrypt them;
  an administrator can't read them directly. (An administrator *can* become SYSTEM, as on any Windows PC.)

**Why it needs your password.** Windows only signs in a third-party tile by handing it a user name and password,
so the service keeps an encrypted copy. If you change your password, Windows refuses the old one once, Eye Unlock
pauses itself, and you save the new one in Setup. It never retries, so it can't lock your account.

## Install

You need 64-bit Windows 10 or 11, a webcam, and an administrator account.
Windows "N" editions also need the Media Feature Pack (for the camera).

### 1. In a virtual machine first
- **VMware Workstation Player** or **VirtualBox** (with its Extension Pack) can pass your USB webcam through to the VM.
  Hyper-V's enhanced session can't pass a webcam to the sign-in screen, so use VMware or VirtualBox for this.
- Install Windows in the VM, sign in, then **take a snapshot**.
- Optionally run the tile self-test first: [native/ProviderSmokeTest/README.md](native/ProviderSmokeTest/README.md).

### 2. Install the app and service (no sign-in tile yet)
Unzip, open **PowerShell as administrator** in the unzipped folder, and run:
```
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

### 3. Enrol and test
Open **Eye Unlock Setup** from the Start menu (it asks for administrator rights).
1. **Enrol face:** sit at arm's length with light in front of you. Follow the prompts (straight, turn each way,
   chin up and down), then blink 3 times. Takes about 30 seconds.
2. **Test:** checks the camera against your saved face exactly like the sign-in screen does. Try different
   lighting, glasses on and off, and **ask someone else to try**: they should get "No match".
3. **Windows password:** for a Microsoft account, the user name is your email address and the domain is
   `MicrosoftAccount` (Setup fills these in when it can). For a local account it's your user name and the PC name.
4. **Settings:** camera number, live-person check, strictness, walk-away lock.

### 4. Turn on the sign-in tile
```
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1 -EnableSignInTile
```
Press **Win+L**, select **Sign-in options**, and pick the eye icon. Windows remembers the last option you used.
Add `-MakeDefault` to make the sign-in screen always open on Eye unlock.
If you use a Microsoft account and no eye icon appears, turn off *Settings > Accounts > Sign-in options >
"For improved security, only allow Windows Hello sign-in for Microsoft accounts on this device"*.

### Walk-away lock
The tray app (eye icon by the clock) starts with Windows. It turns the camera on only after the keyboard and mouse
have been idle for 10 seconds, so it stays out of your way and out of video calls. If it then can't see you for
20 seconds, it shows a 5-second countdown and locks the PC. Moving the mouse cancels it. A camera problem or a
dark room never locks you out. Right-click the icon to pause it, turn it off, or lock now. When you come back,
the lock screen's Eye unlock option signs you in.

## Uninstall
```
powershell -ExecutionPolicy Bypass -File .\scripts\uninstall.ps1
```
It removes the tile first, then the service, tray app, files, and your encrypted face and password.
To turn off only the tile: `scripts\disable-tile.cmd` (works in Safe Mode too).

## Build from source
- Everything C#: `dotnet build EyeUnlock.sln` (.NET 8 SDK). It also builds on Linux and macOS with
  `EnableWindowsTargeting`, which is how the zip was made.
- The tile: `scripts\build.ps1` on Windows with Visual Studio 2022 C++ tools and CMake, or cross-compile on Linux:
  `cmake -S native/EyeUnlockProvider -B build -DCMAKE_TOOLCHAIN_FILE=native/EyeUnlockProvider/mingw-toolchain.cmake && cmake --build build`.
- Tests: `scripts/get-test-faces.sh` (or `.ps1`) to fetch a few OpenCV test photos, then `dotnet test`.

## What was tested, and what wasn't
Built and tested on Linux, because that's where it was written:
- **34 automated tests pass**: the real models run on real photos (one face found in each, same-photo variants match,
  three strangers rejected, a still photo of the enrolled face is refused by the blink check even when moved, tilted
  and scaled), plus blink and head-turn logic, walk-away timing, matching rules, encrypted storage and tamper detection,
  and both pipe protocols.
- The sign-in tile DLL **compiles for 64-bit Windows** and depends only on Windows' own DLLs.
- All three Windows apps **build and publish** as a self-contained 64-bit Windows app.

**Not run yet, needs your Windows VM:** the tile on a real sign-in screen, the service with a real webcam from
the sign-in screen, the Setup and tray windows, DPAPI, the install scripts, and the tile self-test.
Expect to tune camera number, lighting and strictness on your machine.

Logs: `C:\ProgramData\EyeUnlock\logs\service.log` and `provider.log`.

Third-party models and licences: [THIRD-PARTY.md](THIRD-PARTY.md).
