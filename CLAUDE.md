# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Eye Unlock adds a webcam face + blink sign-in option to the Windows sign-in/lock screen, plus a tray app that locks the PC when the user walks away. C# (.NET 8) except for the sign-in tile, which is native C++.

## Safety

- **Never run `install.ps1`, `uninstall.ps1`, `disable-tile.cmd`, the service, or the tile self-test on this PC without explicit permission.** They change HKLM, a LocalSystem service and the sign-in screen. The project's rule is: a Windows VM with a snapshot first. `RECOVERY.md` covers a broken sign-in screen.
- `uninstall.ps1` also deletes the enrolled face and saved password, unless run with `-KeepData`.
- Installed on this PC on 2026-12-20 at Varun's request: app, service and tray in `C:\Program Files\EyeUnlock`. The sign-in tile was registered the same day, so this PC's real lock screen loads `EyeUnlockProvider.dll`: be extra careful with C++ changes. Automated tests only cover `EyeUnlock.Core`. `install.ps1 -EnableSignInTile` stops the tray app and doesn't restart it. Eye unlock is also the default sign-in option here (`-MakeDefault`, the `DefaultCredentialProvider` policy).

## Commands

```bash
dotnet build EyeUnlock.sln

# Tests (xUnit); the test project rolls forward to a newer .NET when the .NET 8 runtime is missing
dotnet test tests/EyeUnlock.Core.Tests
dotnet test tests/EyeUnlock.Core.Tests --filter "FullyQualifiedName~LivenessTests.Blink_IsDetected"
```

```powershell
# Photos for EngineTests (gitignored); there is also a .sh version
powershell -ExecutionPolicy Bypass -File scripts\get-test-faces.ps1

# Tests + self-contained publish + native tile, into dist\EyeUnlock-windows-x64
powershell -ExecutionPolicy Bypass -File scripts\build.ps1                    # needs a C++ compiler
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -UsePrebuiltTile   # without one

# Native tile only (Visual Studio 2022 C++ tools + CMake; neither is installed on this PC as of 2026-12-20)
cmake -S native/EyeUnlockProvider -B native/EyeUnlockProvider/build -A x64
cmake --build native/EyeUnlockProvider/build --config Release
```

Traps:

- **`EngineTests` are skipped when the photos are missing.** After touching `Vision/`, `Matching/` or `Auth/`, fetch the photos and check for 0 skipped.
- **`-UsePrebuiltTile` copies the DLL from the zip**, so C++ changes are not in the output.
- **`install.ps1` without `-Source` takes `dist\EyeUnlock-windows-x64` first**, then the prebuilt `EyeUnlock-windows-x64\`. An old `dist` build therefore wins; rebuild before installing.
- `EyeUnlock-windows-x64\` and `tools\tile-self-test\` are prebuilt binaries. Don't edit them. Git keeps only the tile DLL from the first one.

## Architecture

```
LogonUI.exe (SYSTEM) ─ EyeUnlockProvider.dll ──Provider pipe──┐
EyeUnlock.Setup.exe (administrator) ───────────Admin pipe─────┤ EyeUnlock.Service.exe (LocalSystem)
EyeUnlock.Tray.exe (signed-in user) ───────────User pipe──────┘
EyeUnlock.Core.dll: engine, matching, liveness and IPC types, shared by the three C# programs
```

**The tile stays C++ and minimal.** It is loaded inside LogonUI, where a crash or a .NET runtime clash can take down the sign-in screen. It only shows status and relays; camera and face work belongs in the service.

**Sign-in flow:**
1. Selecting the tile starts a scan thread (`Credential.cpp`) that sends `AUTH`.
2. `ProviderPipeServer` checks lockout, enrolment and stale password, then `CameraAuthService` runs Core's `Authenticator`. Only one camera check runs at a time; a new request cancels the older one.
3. On success the service sends the saved user name, domain and password. The scan thread posts to a message-only window, because LogonUI's event interfaces may only be called from its UI thread.
4. `CredentialsChanged` makes LogonUI auto-submit, and `GetSerialization` packs the logon and clears the password (single use).
5. If Windows refuses the logon, `ReportResult` sends `RESULT <NTSTATUS>`. The service marks the credential `NeedsUpdate` and stops using it, so it can't lock the account. Keep this no-retry behaviour.

**Two wire protocols:** the Provider pipe uses ASCII lines with Base64 fields (`ProviderProtocol.cs`, parsed by hand in `Credential.cpp`/`PipeClient.cpp`). The Admin and User pipes use length-prefixed JSON (`Messages.cs`, `ServiceClient.cs`). The service sends `NOOP` every second during a check: a failed write is how it notices that the tile has gone.

**Trust checks:** each pipe has its own ACL. The service accepts only `System32\LogonUI.exe` on the Provider pipe, and the tile accepts only `EyeUnlock.Service.exe` from the DLL's own folder. The User pipe serves only the enrolled SID and returns match yes/no without scores.

**Who uses the camera:** Setup and Tray open the camera and run their own `FaceEngine`, sending only numbers (`FaceProbe`) to the service for matching. For sign-in the service uses the camera itself. The template never leaves the service.

**Camera choice:** `CameraIndex` -1 (`AnyCamera`, the default) uses `AnyCameraFrameSource`: it moves to another connected camera after 2 s without a face or when one is unplugged. Callers must call `source.Report(faceSeen)` for each frame, otherwise it never switches. It passes over dark cameras (lid shut) on purpose: the tray treats "too dark" as unknown, which would stop the walk-away lock. DirectShow is tried before Media Foundation because it opens several seconds faster.

**Matching and liveness** (`Authenticator`, `Matcher`, `LivenessDetector`):
- A match needs both the face embedding and the eye texture to agree, each averaged over the 3 closest samples.
- Liveness is fed whenever the *face* passes, even if the eyes don't, because closed eyes fail the eye check during a blink. Requiring a full match there would break blink detection.
- Only `WrongFace` outcomes count towards the lockout. The lockout is in memory, so a service restart clears it.

**Embedding models:** `FaceEngine` uses SFace instead of OpenFace if its file is in `models\`. Templates record the `EmbedderId`; another model's template never matches, so changing the model means enrolling again. Thresholds per model are in `EmbedderIds.cs`.

**Walk-away lock:** `PresenceMonitor` (pure logic, tested) decides and `TrayContext` acts. An unknown state (camera busy, dark) or recent input must never lock the PC.

**Data** is in `C:\ProgramData\EyeUnlock`: `template.bin` and `credential.bin` use DPAPI as SYSTEM, so data saved while running the service with `--console` can't be read by the installed service, and vice versa. `settings.json` is plain. Logs are `logs\service.log` and `logs\provider.log`.

## Values that must stay in sync

| Value | Places |
|---|---|
| Tile CLSID `{68CBE292-…}` | `Common.h`, `SmokeTest.cpp`, `install.ps1`, `uninstall.ps1`, `disable-tile.cmd`, `RECOVERY.md` |
| Provider pipe name and line protocol | `Messages.cs`, `ProviderProtocol.cs` ↔ `Common.h`, `Credential.cpp`, `SmokeTest.cpp` |
| `HKLM\SOFTWARE\EyeUnlock` (`EnrolledSid`, `DisableTile`) | `Infrastructure.cs`, `Common.h`, `Helpers.cpp`, `Provider.cpp`, scripts |
| Service name `EyeUnlockSvc` | `Program.cs` (Service), `install.ps1`, `uninstall.ps1`, `get-sface.ps1` |
| Kill-switch file `EyeUnlock.disable` | `Common.h`, `uninstall.ps1`, `RECOVERY.md` |

## Project conventions

- `EyeUnlock.Core` targets plain `net8.0` and must stay cross-platform, so it can be tested without Windows. Windows-only code goes in the Service, Setup or Tray projects.
- The WinForms UI is written in code only (no designer files). Setup and Tray have `ImplicitUsings` off, and share `src/Shared/UiHelpers.cs` as a linked file.
- `FaceEngine` is not thread-safe.
- Inside `RunAsClient`, use only types that are already loaded: an assembly load fails under impersonation and stays failed until the service restarts (this once broke saving the password).
- The tile must never hide or replace the password and PIN options, and both kill switches (`DisableTile` and `EyeUnlock.disable`) must keep working.
