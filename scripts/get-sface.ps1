<#
  Optional: downloads OpenCV's SFace face-recognition model (Apache 2.0), which tells faces apart much better
  than the OpenFace model that ships with Eye Unlock. After this, open Eye Unlock Setup and enrol again
  (templates from different models can't be compared). Run as administrator.
#>
$ErrorActionPreference = 'Stop'
$url = 'https://github.com/opencv/opencv_zoo/raw/main/models/face_recognition_sface/face_recognition_sface_2021dec.onnx'
$models = Join-Path $env:ProgramFiles 'EyeUnlock\models'
if (-not (Test-Path $models)) { throw "Eye Unlock isn't installed in $models" }
$target = Join-Path $models 'face_recognition_sface_2021dec.onnx'
Write-Host "Downloading $url"
Invoke-WebRequest -Uri $url -OutFile "$target.part" -UseBasicParsing
if ((Get-Item "$target.part").Length -lt 30MB) { Remove-Item "$target.part"; throw 'Download looks wrong (too small).' }
Move-Item "$target.part" $target -Force
Write-Host "SHA-256: $((Get-FileHash $target).Hash)"
Restart-Service EyeUnlockSvc
Get-Process EyeUnlock.Tray -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Process (Join-Path $env:ProgramFiles 'EyeUnlock\EyeUnlock.Tray.exe')
Write-Host 'SFace installed. Now open Eye Unlock Setup and enrol your face again.' -ForegroundColor Green
