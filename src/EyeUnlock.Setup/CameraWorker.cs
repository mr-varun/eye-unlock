using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using EyeUnlock.Core.Auth;
using EyeUnlock.Core.Vision;
using EyeUnlock.Ui;

namespace EyeUnlock.Setup;

/// <summary>Reads the camera on a background thread and analyses each frame.</summary>
internal sealed class CameraWorker : IDisposable
{
    private readonly FaceEngine _engine;
    private Thread? _thread;
    private volatile bool _stop;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    /// <summary>Raised on the worker thread. The receiver owns the bitmap.</summary>
    public event Action<Bitmap, FaceAnalysis?, double>? Frame;
    public event Action<string>? Failed;

    public CameraWorker(FaceEngine engine) => _engine = engine;
    public bool Running => _thread != null;

    public void Start(int cameraIndex)
    {
        Stop();
        _stop = false;
        _thread = new Thread(() => Run(cameraIndex)) { IsBackground = true, Name = "camera" };
        _thread.Start();
    }

    private void Run(int index)
    {
        try
        {
            using var cam = CameraFrameSource.Open(index);
            while (!_stop)
            {
                using var frame = cam.Read();
                if (frame == null) { Thread.Sleep(30); continue; }
                FaceAnalysis? a;
                lock (_engine) a = _engine.Analyze(frame);
                cam.Report(a != null);
                var bmp = UiHelpers.ToBitmap(frame, mirror: true);
                Frame?.Invoke(bmp, a, _clock.Elapsed.TotalSeconds);
            }
        }
        catch (Exception ex) { Failed?.Invoke(ex.Message); }
    }

    public void Stop()
    {
        _stop = true;
        _thread?.Join(3000);
        _thread = null;
    }

    public void Dispose() => Stop();
}
