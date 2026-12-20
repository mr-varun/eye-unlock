#!/bin/sh
# Fetches a few face photos from OpenCV's test data for the engine tests (not shipped with Eye Unlock).
set -e
dest="$(cd "$(dirname "$0")/.." && pwd)/tests/EyeUnlock.Core.Tests/TestData/faces"
tmp="$(mktemp -d)"
git clone --depth 1 --filter=blob:none --sparse https://github.com/opencv/opencv_extra "$tmp/opencv_extra"
cd "$tmp/opencv_extra"
# MSYS_NO_PATHCONV: stops Git Bash turning /testdata into a Windows path
MSYS_NO_PATHCONV=1 git sparse-checkout set --no-cone /testdata/cv/dnn_face/recognition /testdata/dnn/grace_hopper_227.png
mkdir -p "$dest"
cp testdata/cv/dnn_face/recognition/*.jpg testdata/dnn/grace_hopper_227.png "$dest/"
rm -rf "$tmp"
echo "Test faces in $dest"
