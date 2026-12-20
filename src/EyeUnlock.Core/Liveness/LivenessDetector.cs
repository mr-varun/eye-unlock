namespace EyeUnlock.Core.Liveness;

/// <summary>One frame's measurements, already known to belong to the matched face.</summary>
public readonly record struct LivenessFrame(double TimeSeconds, float EyeAspectRatio, float Yaw, float Pitch, float Roll = 0);

/// <summary>
/// Looks for signs of a live person across frames: a blink (eye aspect ratio drops and recovers quickly),
/// or, if allowed, a clear head turn (the nose moves relative to the eyes while the head stays level).
/// Landmarks jitter by about 0.1 in yaw on a photo that is tilted or moved, so the head-turn rule needs a
/// steady turn of 0.25 or more with little roll; the blink rule is the stronger one and is the default.
/// This stops a printed photo. It does not stop a good video of you played on a screen.
/// </summary>
public sealed class LivenessDetector
{
    private readonly LivenessMode _mode;
    private readonly float _enrolledOpen;
    private readonly List<LivenessFrame> _history = new();
    private bool _closed;
    private bool _waitForOpen;
    private double _closedSince;
    private float _yawMin = float.MaxValue, _yawMax = float.MinValue;
    private float _pitchMin = float.MaxValue, _pitchMax = float.MinValue;
    private float _rollMin = float.MaxValue, _rollMax = float.MinValue;

    public float ClosedRatio { get; init; } = 0.70f;      // closed when EAR < baseline * this
    public float ReopenRatio { get; init; } = 0.85f;      // open again when EAR > baseline * this
    public double MaxBlinkSeconds { get; init; } = 0.8;
    public float HeadTurnRange { get; init; } = 0.25f;    // in inter-ocular units, after smoothing
    public float HeadNodRange { get; init; } = 0.25f;
    public float MaxRollRangeDegrees { get; init; } = 5f;  // a real turn keeps the head level; a waved photo doesn't

    public int Blinks { get; private set; }
    public bool HeadMoved { get; private set; }
    public float Baseline { get; private set; }

    public LivenessDetector(LivenessMode mode, float enrolledOpenEyeRatio = 0)
    {
        _mode = mode;
        _enrolledOpen = enrolledOpenEyeRatio;
    }

    public bool IsLive => _mode switch
    {
        LivenessMode.Off => true,
        LivenessMode.BlinkOnly => Blinks >= 1,
        _ => Blinks >= 1 || HeadMoved,
    };

    public string Hint => _mode switch
    {
        LivenessMode.Off => "",
        LivenessMode.BlinkOnly => "Blink once",
        _ => "Blink, or turn your head slowly to one side",
    };

    public void Reset()
    {
        _history.Clear(); _closed = false; _waitForOpen = false; Blinks = 0; HeadMoved = false; Baseline = 0;
        _yawMin = _pitchMin = _rollMin = float.MaxValue; _yawMax = _pitchMax = _rollMax = float.MinValue;
    }

    public bool Feed(LivenessFrame f)
    {
        _history.Add(f);
        // keep about 3 seconds
        while (_history.Count > 2 && f.TimeSeconds - _history[0].TimeSeconds > 3.0) _history.RemoveAt(0);

        Baseline = OpenBaseline();
        if (Baseline > 0)
        {
            if (_waitForOpen)
            {
                if (f.EyeAspectRatio > Baseline * ReopenRatio) _waitForOpen = false;
            }
            else if (!_closed && f.EyeAspectRatio < Baseline * ClosedRatio)
            {
                _closed = true; _closedSince = f.TimeSeconds;
            }
            else if (_closed && f.EyeAspectRatio > Baseline * ReopenRatio)
            {
                _closed = false;
                if (f.TimeSeconds - _closedSince <= MaxBlinkSeconds) Blinks++;
            }
            else if (_closed && f.TimeSeconds - _closedSince > MaxBlinkSeconds * 2)
            {
                _closed = false; _waitForOpen = true; // eyes shut too long, or a photo of closed eyes: not a blink
            }
        }

        if (_history.Count >= 3)
        {
            // median of the last 3 frames, so one jittery landmark fit can't fake a turn
            float yaw = Median3(_history[^1].Yaw, _history[^2].Yaw, _history[^3].Yaw);
            float pitch = Median3(_history[^1].Pitch, _history[^2].Pitch, _history[^3].Pitch);
            _yawMin = Math.Min(_yawMin, yaw); _yawMax = Math.Max(_yawMax, yaw);
            _pitchMin = Math.Min(_pitchMin, pitch); _pitchMax = Math.Max(_pitchMax, pitch);
        }
        _rollMin = Math.Min(_rollMin, f.Roll); _rollMax = Math.Max(_rollMax, f.Roll);
        bool turned = _yawMax - _yawMin >= HeadTurnRange || _pitchMax - _pitchMin >= HeadNodRange;
        if (turned && _rollMax - _rollMin <= MaxRollRangeDegrees) HeadMoved = true;
        return IsLive;
    }

    private static float Median3(float a, float b, float c) => Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));

    /// <summary>"Eyes open" level: the 75th percentile of recent ratios, or the enrolled value until enough frames arrive.</summary>
    private float OpenBaseline()
    {
        if (_history.Count < 4) return _enrolledOpen;
        var sorted = _history.Select(h => h.EyeAspectRatio).OrderBy(v => v).ToArray();
        float p75 = sorted[(int)Math.Floor((sorted.Length - 1) * 0.75)];
        return p75;
    }
}
