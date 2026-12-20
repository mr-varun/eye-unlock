@echo off
rem Turns off only the Eye unlock sign-in tile. Works from a normal admin prompt and from Safe Mode.
rem Run as administrator. Your password and PIN sign-in are not affected.
reg delete "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{68CBE292-8721-45FA-852C-3B2A9B821F27}" /f
rem Stop it being the default sign-in option, if it is.
reg query "HKLM\SOFTWARE\Policies\Microsoft\Windows\System" /v DefaultCredentialProvider 2>nul | find /i "{68CBE292-8721-45FA-852C-3B2A9B821F27}" >nul && reg delete "HKLM\SOFTWARE\Policies\Microsoft\Windows\System" /v DefaultCredentialProvider /f
reg add "HKLM\SOFTWARE\EyeUnlock" /v DisableTile /t REG_DWORD /d 1 /f
echo.
echo Eye unlock sign-in tile is off. To turn it back on, run: install.ps1 -EnableSignInTile
pause
