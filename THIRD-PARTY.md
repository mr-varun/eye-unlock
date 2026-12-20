# Third-party components

| Component | Use | Licence |
|---|---|---|
| OpenCV 4.14 via OpenCvSharp4 (shimat) | camera, image processing, model runtime | Apache 2.0 (OpenCV), Apache 2.0 (OpenCvSharp) |
| YuNet `yunet_n_640_640.onnx` (Shiqi Yu, libfacedetection.train) | face detection | BSD 3-Clause |
| Facemark LBF `lbfmodel.yaml` (Laksono Kurnianggoro, OpenCV GSoC 2017) | 68 face landmarks (eyes, nose, blink) | released for OpenCV's face module; no separate licence file. Trained on academic face datasets (300-W), which are meant for non-commercial use: fine for your own PC, check before selling anything built on it. |
| OpenFace `openface.nn4.small2.v1.t7` (Carnegie Mellon University) | face embedding (default) | Apache 2.0 |
| SFace `face_recognition_sface_2021dec.onnx` (optional, downloaded by `scripts/get-sface.ps1`) | stronger face embedding | Apache 2.0 |
| .NET 8 runtime, Windows Forms | apps and service | MIT |
