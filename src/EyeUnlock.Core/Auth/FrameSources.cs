using OpenCvSharp;

namespace EyeUnlock.Core.Auth;

public interface IFrameSource : IDisposable
{
    /// <summary>Returns the next BGR frame, or null when none is available right now.</summary>
    Mat? Read();
    /// <summary>Tells the source whether the last frame had a face in it. Only sources with several cameras care.</summary>
    void Report(bool faceSeen) { }
}

/// <summary>
/// A webcam through OpenCV. On Windows it tries DirectShow first (first picture in about 1 s, against 4 to 6 s with
/// Media Foundation on the test PC), then Media Foundation. A camera that opens but sends no picture counts as failed.
/// </summary>
public sealed class CameraFrameSource : IFrameSource
{
    private readonly VideoCapture _cap;

    public CameraFrameSource(int index, int width = 640, int height = 480)
    {
        var apis = OperatingSystem.IsWindows()
            ? new[] { VideoCaptureAPIs.DSHOW, VideoCaptureAPIs.MSMF }
            : new[] { VideoCaptureAPIs.ANY };
        foreach (var api in apis)
        {
            // Media Foundation's hardware transforms only make opening slower.
            var cap = api == VideoCaptureAPIs.MSMF
                ? new VideoCapture(index, api, new[] { (int)VideoCaptureProperties.HwAcceleration, 0 })
                : new VideoCapture(index, api);
            if (cap.IsOpened())
            {
                cap.Set(VideoCaptureProperties.FrameWidth, width);
                cap.Set(VideoCaptureProperties.FrameHeight, height);
                if (SendsPictures(cap)) { _cap = cap; return; }
            }
            cap.Dispose();
        }
        throw new InvalidOperationException($"Could not open camera {index}. Is another app using it, or is camera access turned off?");
    }

    // Also skips the first few frames: many webcams return dark ones while exposure settles.
    private static bool SendsPictures(VideoCapture cap)
    {
        int good = 0;
        for (int i = 0; i < 5; i++)
        {
            using var warm = new Mat();
            if (cap.Read(warm) && !warm.Empty()) good++;
            else if (good == 0 && i >= 2) return false;
        }
        return good > 0;
    }

    /// <summary>Opens the camera from the settings: one fixed camera, or any connected one (<see cref="EyeUnlockSettings.AnyCamera"/>).</summary>
    public static IFrameSource Open(int index) =>
        index == EyeUnlockSettings.AnyCamera ? new AnyCameraFrameSource() : new CameraFrameSource(index);

    public Mat? Read()
    {
        var m = new Mat();
        if (!_cap.Read(m) || m.Empty()) { m.Dispose(); return null; }
        return m;
    }

    public void Dispose() => _cap.Dispose();

    /// <summary>Lists camera indexes that open, for the setup app.</summary>
    public static List<int> Probe(int max = 5)
    {
        var found = new List<int>();
        for (int i = 0; i < max; i++)
        {
            try { using var c = new CameraFrameSource(i, 320, 240); found.Add(i); }
            catch { }
        }
        return found;
    }
}

/// <summary>
/// Uses whichever connected camera can see a face. Starts with the one that saw a face last time, moves to another
/// when no face shows up for a while or the camera is unplugged, and stays put when there is no better one.
/// </summary>
public sealed class AnyCameraFrameSource : IFrameSource
{
    private const int MaxNullFrames = 10;
    private static int _lastGood; // a hint only: numbers shift when cameras are plugged in or out

    private readonly Func<int, IFrameSource> _open;
    private readonly Func<double> _clock;
    private readonly int _count;
    private IFrameSource _current;
    private double _noFaceSince, _nextSwitch;
    private int _nullFrames;

    public double NoFaceSeconds { get; init; } = 2;
    /// <summary>Wait this long before looking again after finding no better camera.</summary>
    public double RescanSeconds { get; init; } = 5;
    /// <summary>Average brightness (0-255) below which a camera is passed over, such as a laptop's with the lid shut.</summary>
    public const double DarkLimit = 20;
    public int CurrentIndex { get; private set; }

    public AnyCameraFrameSource() : this(i => new CameraFrameSource(i), _lastGood) { }

    public AnyCameraFrameSource(Func<int, IFrameSource> open, int first = 0, int count = 5, Func<double>? clock = null)
    {
        _open = open; _count = count;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _clock = clock ?? (() => sw.Elapsed.TotalSeconds);
        var found = FindFrom(first, count, allowDark: false) ?? FindFrom(first, count, allowDark: true)
            ?? throw new InvalidOperationException("No working camera found. Is one connected, in use by another app, or is camera access turned off?");
        (_current, CurrentIndex) = found;
        _noFaceSince = _clock();
    }

    private (IFrameSource, int)? FindFrom(int first, int tries, bool allowDark)
    {
        for (int k = 0; k < tries; k++)
        {
            int i = (first + k) % _count;
            IFrameSource? c = null;
            try
            {
                c = _open(i);
                using var frame = c.Read();
                if (frame != null && (allowDark || IsBright(frame))) return (c, i);
            }
            catch { /* not connected or busy: try the next one */ }
            c?.Dispose();
        }
        return null;
    }

    private static bool IsBright(Mat m) { var s = Cv2.Mean(m); return (s.Val0 + s.Val1 + s.Val2) / 3 >= DarkLimit; }

    private void Switch(bool currentIsDead)
    {
        _nullFrames = 0;
        // The current camera stays open until another one works, so a PC with one camera sees no interruption.
        if (currentIsDead) _current.Dispose();
        var found = FindFrom(CurrentIndex + 1, currentIsDead ? _count : _count - 1, allowDark: currentIsDead);
        if (found is var (source, index))
        {
            if (!currentIsDead) _current.Dispose();
            _current = source; CurrentIndex = index;
            _nextSwitch = 0;
        }
        else _nextSwitch = _clock() + RescanSeconds;
        _noFaceSince = _clock();
    }

    public Mat? Read()
    {
        Mat? m = null;
        try { m = _current.Read(); } catch { /* unplugged */ }
        if (m != null) { _nullFrames = 0; return m; }
        if (++_nullFrames >= MaxNullFrames && _clock() >= _nextSwitch) Switch(currentIsDead: true);
        return null;
    }

    public void Report(bool faceSeen)
    {
        double now = _clock();
        if (faceSeen) { _noFaceSince = now; _lastGood = CurrentIndex; }
        else if (now - _noFaceSince >= NoFaceSeconds && now >= _nextSwitch) Switch(currentIsDead: false);
    }

    public void Dispose() => _current.Dispose();
}

/// <summary>Plays back a list of images: for tests and for trying the engine on saved pictures.</summary>
public sealed class ImageSequenceFrameSource : IFrameSource
{
    private readonly IReadOnlyList<Func<Mat>> _frames;
    private int _next;
    public bool Loop { get; init; }

    public ImageSequenceFrameSource(IReadOnlyList<Func<Mat>> frames) => _frames = frames;
    public static ImageSequenceFrameSource FromFiles(IEnumerable<string> files, bool loop = false) =>
        new(files.Select(f => (Func<Mat>)(() => Cv2.ImRead(f))).ToList()) { Loop = loop };

    public Mat? Read()
    {
        if (_next >= _frames.Count) { if (!Loop || _frames.Count == 0) return null; _next = 0; }
        return _frames[_next++]();
    }

    public void Dispose() { }
}
