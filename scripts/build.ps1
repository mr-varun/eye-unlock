<#
  Builds everything on Windows from source into .\dist\EyeUnlock-windows-x64.
  Needs: .NET 8 SDK; for the sign-in tile, Visual Studio 2022 with "Desktop development with C++" and CMake.
  Without a C++ compiler, pass -UsePrebuiltTile to reuse the EyeUnlockProvider.dll from the zip. Changes made in
  native\EyeUnlockProvider are then NOT in the result.
#>
param([switch]$UsePrebuiltTile)
$ErrorActionPreference = 'Stop'
function Assert-Ok([string]$what) { if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)." } }
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$out = Join-Path $root 'dist\EyeUnlock-windows-x64'
Push-Location $root
try {
    dotnet test tests\EyeUnlock.Core.Tests -c Release
    Assert-Ok 'Tests'
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    foreach ($p in 'EyeUnlock.Service', 'EyeUnlock.Setup', 'EyeUnlock.Tray') {
        dotnet publish "src\$p" -c Release -r win-x64 --self-contained -p:DebugType=none -o $out
        Assert-Ok "Publishing $p"
    }
    Remove-Item (Join-Path $out 'opencv_videoio_ffmpeg*.dll') -ErrorAction SilentlyContinue
    Copy-Item models (Join-Path $out 'models') -Recurse -Force

    $native = Join-Path $root 'native\EyeUnlockProvider'
    $prebuilt = Join-Path $root 'EyeUnlock-windows-x64\EyeUnlockProvider.dll'
    if ($UsePrebuiltTile) {
        if (-not (Test-Path $prebuilt)) { throw "No prebuilt tile at $prebuilt" }
        Write-Warning 'Using the prebuilt EyeUnlockProvider.dll, not the C++ source.'
        Copy-Item $prebuilt $out -Force
    } elseif (Get-Command cmake -ErrorAction SilentlyContinue) {
        cmake -S $native -B (Join-Path $native 'build') -A x64
        Assert-Ok 'CMake configure'
        cmake --build (Join-Path $native 'build') --config Release
        Assert-Ok 'CMake build'
        Copy-Item (Join-Path $native 'build\Release\EyeUnlockProvider.dll') $out -Force
    } else { throw 'Need CMake and Visual Studio C++ tools to build EyeUnlockProvider.dll, or pass -UsePrebuiltTile.' }
    Write-Host "Built into $out. Install with: scripts\install.ps1 -Source `"$out`""
} finally { Pop-Location }
