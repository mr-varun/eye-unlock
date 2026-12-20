<#
  Removes Eye Unlock completely: the sign-in tile first, then the service, tray app, files and saved data.
      powershell -ExecutionPolicy Bypass -File .\scripts\uninstall.ps1            # remove everything
      powershell -ExecutionPolicy Bypass -File .\scripts\uninstall.ps1 -KeepData  # keep your enrolled face and settings
#>
param([switch]$KeepData)
$ErrorActionPreference = 'Continue'
$Clsid = '{68CBE292-8721-45FA-852C-3B2A9B821F27}'
$ServiceName = 'EyeUnlockSvc'
$Dest = Join-Path $env:ProgramFiles 'EyeUnlock'

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this from an administrator PowerShell.'
}

# 1. The sign-in tile, first, so the sign-in screen stops loading it
Remove-Item "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$Clsid" -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item "HKLM:\SOFTWARE\Classes\CLSID\$Clsid" -Recurse -Force -ErrorAction SilentlyContinue
$polKey = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System'
if ((Get-ItemProperty $polKey -Name DefaultCredentialProvider -ErrorAction SilentlyContinue).DefaultCredentialProvider -eq $Clsid) {
    Remove-ItemProperty $polKey -Name DefaultCredentialProvider -ErrorAction SilentlyContinue
}
Write-Host 'Sign-in tile removed.'

# 2. Tray app and its autostart
Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'EyeUnlockTray' -ErrorAction SilentlyContinue
Get-Process EyeUnlock.Tray, EyeUnlock.Setup -ErrorAction SilentlyContinue | Stop-Process -Force

# 3. Service
if (Get-Service $ServiceName -ErrorAction SilentlyContinue) {
    Stop-Service $ServiceName -Force -ErrorAction SilentlyContinue
    & sc.exe delete $ServiceName | Out-Null
    Write-Host 'Service removed.'
}

# 4. Files (the DLL can stay locked until the next restart if the sign-in screen loaded it)
Start-Sleep 2
Remove-Item (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Eye Unlock') -Recurse -Force -ErrorAction SilentlyContinue
if (Test-Path $Dest) {
    Remove-Item $Dest -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path $Dest) { Write-Warning "Some files in $Dest are in use. Restart Windows and delete that folder." }
}

# 5. Data: encrypted face template, encrypted password, settings, logs
if (-not $KeepData) {
    $data = Join-Path $env:ProgramData 'EyeUnlock'
    if (Test-Path $data) {
        Get-ChildItem $data -Recurse -File | ForEach-Object {
            try { [IO.File]::WriteAllBytes($_.FullName, (New-Object byte[] ([Math]::Min($_.Length, 1MB)))) } catch {}
        }
        Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
    }
    Remove-Item 'HKLM:\SOFTWARE\EyeUnlock' -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host 'Saved face, password and settings deleted.'
}
Remove-Item (Join-Path $env:SystemDrive 'EyeUnlock.disable') -Force -ErrorAction SilentlyContinue
Write-Host 'Eye Unlock is uninstalled.' -ForegroundColor Green
