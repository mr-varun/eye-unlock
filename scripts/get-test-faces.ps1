# Fetches a few face photos from OpenCV's test data for the engine tests (not shipped with Eye Unlock). Needs git.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$dest = Join-Path $root 'tests\EyeUnlock.Core.Tests\TestData\faces'
$tmp = Join-Path $env:TEMP ("eu-faces-" + [guid]::NewGuid())
git clone --depth 1 --filter=blob:none --sparse https://github.com/opencv/opencv_extra "$tmp\opencv_extra"
Push-Location "$tmp\opencv_extra"
git sparse-checkout set --no-cone /testdata/cv/dnn_face/recognition /testdata/dnn/grace_hopper_227.png
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item testdata\cv\dnn_face\recognition\*.jpg, testdata\dnn\grace_hopper_227.png $dest
Pop-Location
Remove-Item $tmp -Recurse -Force
Write-Host "Test faces in $dest"
