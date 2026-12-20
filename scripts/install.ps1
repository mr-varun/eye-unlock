<#
  Installs Eye Unlock. Run in an administrator PowerShell from the folder you unzipped:

      powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1                 # step 1: app, service, tray (no sign-in tile yet)
      powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1 -EnableSignInTile   # step 2: add the "Eye unlock" sign-in option

  Do step 2 only after Eye Unlock Setup shows your face and password as saved, and the Test tab works.
  TRY ALL OF THIS IN A WINDOWS VIRTUAL MACHINE WITH A SNAPSHOT FIRST. See README.md and RECOVERY.md.
#>
param(
    [switch]$EnableSignInTile,
    [switch]$MakeDefault,   # with -EnableSignInTile: the sign-in screen opens on Eye unlock (PIN and password stay under Sign-in options)
    [string]$Source
)
$ErrorActionPreference = 'Stop'
$Clsid = '{68CBE292-8721-45FA-852C-3B2A9B821F27}'
$ServiceName = 'EyeUnlockSvc'
$Dest = Join-Path $env:ProgramFiles 'EyeUnlock'

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this from an administrator PowerShell (right-click PowerShell > Run as administrator).'
}
if (-not [Environment]::Is64BitOperatingSystem) { throw 'Eye Unlock needs 64-bit Windows 10 or 11.' }

if (-not $Source) {
    $here = Split-Path -Parent $MyInvocation.MyCommand.Path
    # your own build first, then the ready-made copy from the zip
    foreach ($c in @((Join-Path (Split-Path -Parent $here) 'dist\EyeUnlock-windows-x64'), (Join-Path (Split-Path -Parent $here) 'EyeUnlock-windows-x64'), (Split-Path -Parent $here))) {
        if (Test-Path (Join-Path $c 'EyeUnlock.Service.exe')) { $Source = $c; break }
    }
}
if (-not $Source -or -not (Test-Path (Join-Path $Source 'EyeUnlock.Service.exe'))) { throw 'Could not find the built app (EyeUnlock.Service.exe). Pass -Source <folder>.' }
foreach ($f in 'EyeUnlockProvider.dll', 'EyeUnlock.Setup.exe', 'EyeUnlock.Tray.exe', 'models\yunet_n_640_640.onnx', 'models\lbfmodel.yaml', 'models\openface.nn4.small2.v1.t7') {
    if (-not (Test-Path (Join-Path $Source $f))) { throw "Missing $f in $Source" }
}

Write-Host "Installing from $Source to $Dest"

# Stop running parts so files can be replaced
Get-Process EyeUnlock.Tray, EyeUnlock.Setup -ErrorAction SilentlyContinue | Stop-Process -Force
$svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -ne 'Stopped') { Stop-Service $ServiceName -Force; Start-Sleep 2 }

New-Item -ItemType Directory -Force -Path $Dest | Out-Null
$dllTarget = Join-Path $Dest 'EyeUnlockProvider.dll'
if (Test-Path $dllTarget) {
    # The sign-in screen may still have the old DLL loaded: move it aside instead of overwriting it.
    try { Remove-Item $dllTarget -Force } catch { Rename-Item $dllTarget ("EyeUnlockProvider.old-" + [DateTime]::Now.ToString('yyyyMMddHHmmss') + '.dll') }
}
Copy-Item (Join-Path $Source '*') $Dest -Recurse -Force
foreach ($d in 'scripts') {
    $s = Join-Path (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)) $d
    if (Test-Path $s) { Copy-Item $s $Dest -Recurse -Force }
}

# The service: runs as LocalSystem, starts with Windows, restarts if it crashes
$exe = Join-Path $Dest 'EyeUnlock.Service.exe'
if (-not (Get-Service $ServiceName -ErrorAction SilentlyContinue)) {
    New-Service -Name $ServiceName -BinaryPathName "`"$exe`"" -DisplayName 'Eye Unlock' -StartupType Automatic `
        -Description 'Checks your face with the webcam for the Eye unlock sign-in option and the walk-away lock.' | Out-Null
}
& sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/10000/restart/30000 | Out-Null
Start-Service $ServiceName
Write-Host 'Service started.'

# Tray app for every user who signs in (it stays idle for accounts that aren't enrolled)
New-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'EyeUnlockTray' -Value "`"$(Join-Path $Dest 'EyeUnlock.Tray.exe')`"" -PropertyType String -Force | Out-Null

# Start menu shortcuts
$menu = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Eye Unlock'
New-Item -ItemType Directory -Force -Path $menu | Out-Null
$shell = New-Object -ComObject WScript.Shell
foreach ($s in @(@('Eye Unlock Setup', 'EyeUnlock.Setup.exe'), @('Eye Unlock walk-away lock', 'EyeUnlock.Tray.exe'))) {
    $lnk = $shell.CreateShortcut((Join-Path $menu ($s[0] + '.lnk')))
    $lnk.TargetPath = Join-Path $Dest $s[1]
    $lnk.WorkingDirectory = $Dest
    $lnk.Save()
}

if ($EnableSignInTile) {
    $enrolled = (Get-ItemProperty 'HKLM:\SOFTWARE\EyeUnlock' -Name EnrolledSid -ErrorAction SilentlyContinue).EnrolledSid
    if (-not $enrolled) {
        Write-Warning 'No password has been saved in Eye Unlock Setup yet. The tile will stay hidden until you save it.'
    }
    $clsKey = "HKLM:\SOFTWARE\Classes\CLSID\$Clsid"
    New-Item -Path $clsKey -Force | Out-Null
    Set-ItemProperty -Path $clsKey -Name '(default)' -Value 'EyeUnlockProvider'
    New-Item -Path "$clsKey\InprocServer32" -Force | Out-Null
    Set-ItemProperty -Path "$clsKey\InprocServer32" -Name '(default)' -Value $dllTarget
    Set-ItemProperty -Path "$clsKey\InprocServer32" -Name 'ThreadingModel' -Value 'Apartment'
    $cpKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$Clsid"
    New-Item -Path $cpKey -Force | Out-Null
    Set-ItemProperty -Path $cpKey -Name '(default)' -Value 'EyeUnlockProvider'
    Remove-ItemProperty -Path 'HKLM:\SOFTWARE\EyeUnlock' -Name DisableTile -ErrorAction SilentlyContinue
    if ($MakeDefault) {
        # Windows policy "Assign a default credential provider"
        $polKey = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System'
        if (-not (Test-Path $polKey)) { New-Item -Path $polKey -Force | Out-Null }
        Set-ItemProperty -Path $polKey -Name DefaultCredentialProvider -Value $Clsid
    }
    Write-Host ''
    Write-Host 'Sign-in tile registered. Press Win+L, choose "Sign-in options", and pick the eye icon.' -ForegroundColor Green
    Write-Host 'Your password and PIN options stay available. To remove only the tile: scripts\disable-tile.cmd'
} else {
    Start-Process (Join-Path $Dest 'EyeUnlock.Tray.exe')
    Write-Host ''
    Write-Host 'Installed. Next:' -ForegroundColor Green
    Write-Host '  1. Open "Eye Unlock Setup" from the Start menu: enrol your face, test it, and save your Windows password.'
    Write-Host '  2. Then run:  powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1 -EnableSignInTile'
}
