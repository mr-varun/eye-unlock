using EyeUnlock.Core.Matching;
using EyeUnlock.Core.Vision;

namespace EyeUnlock.Core.Enrollment;

public sealed record PoseStep(string Id, string Instruction, int SamplesNeeded);

public enum FrameVerdict { Accepted, NoFace, MoreThanOneFace, TooBlurry, TooDark, TooBright, EyesClosed, WrongPose, TooSoon, DifferentPerson, Done }

/// <summary>
/// Guides enrolment through several head poses and collects good-quality samples for each.
/// Feed it analysed frames; it says whether each frame was used and what the person should do next.
/// </summary>
public sealed class EnrollmentSession
{
    public static readonly PoseStep[] DefaultSteps =
    {
        new("straight", "Look straight at the camera", 4),
        new("left", "Turn your head a little to one side", 2),
        new("right", "Now turn a little to the other side", 2),
        new("up", "Tilt your chin up a little", 2),
        new("down", "Tilt your chin down a little", 2),
    };

    private readonly PoseStep[] _steps;
    private readonly string _embedderId;
    private readonly List<TemplateSample> _samples = new();
    private readonly List<float> _straightPitch = new();
    private readonly List<float> _straightYaw = new();
    private readonly List<float> _openEar = new();
    private int _step;
    private int _inStep;
    private double _lastAcceptedAt = double.MinValue;

    public float MinSharpness { get; init; } = 12f;
    public float MinEyeRatio { get; init; } = 0.17f;
    public float TurnAmount { get; init; } = 0.10f;
    public float NodAmount { get; init; } = 0.08f;
    public double MinSpacingSeconds { get; init; } = 0.35;
    /// <summary>Squared embedding distance from the straight-on samples above which a frame is treated as another person.</summary>
    public float SamePersonLimit { get; init; } = 0.9f;

    public EnrollmentSession(string embedderId, PoseStep[]? steps = null)
    {
        _embedderId = embedderId;
        _steps = steps ?? DefaultSteps;
    }

    public bool IsComplete => _step >= _steps.Length;
    public PoseStep? CurrentStep => IsComplete ? null : _steps[_step];
    public int SamplesInCurrentStep => _inStep;
    public int TotalSamples => _samples.Count;
    public int TotalNeeded => _steps.Sum(s => s.SamplesNeeded);
    public double Progress => Math.Min(1.0, (double)_samples.Count / TotalNeeded);
    public IReadOnlyList<TemplateSample> Samples => _samples;

    public FrameVerdict Feed(FaceAnalysis? a, double timeSeconds)
    {
        if (IsComplete) return FrameVerdict.Done;
        if (a == null) return FrameVerdict.NoFace;
        if (a.FaceCount > 1) return FrameVerdict.MoreThanOneFace;
        if (a.Brightness < 40) return FrameVerdict.TooDark;
        if (a.Brightness > 225) return FrameVerdict.TooBright;
        if (a.Sharpness < MinSharpness) return FrameVerdict.TooBlurry;
        if (a.EyeAspectRatio < MinEyeRatio) return FrameVerdict.EyesClosed;
        if (timeSeconds - _lastAcceptedAt < MinSpacingSeconds) return FrameVerdict.TooSoon;

        var step = _steps[_step];
        if (!PoseFits(step.Id, a)) return FrameVerdict.WrongPose;

        if (_samples.Count > 0)
        {
            var anchors = _samples.Where(s => s.Pose == "straight").ToList();
            if (anchors.Count == 0) anchors = _samples;
            float nearest = anchors.Min(s => VectorMath.SquaredDistance(s.Face, a.FaceEmbedding));
            if (nearest > SamePersonLimit) return FrameVerdict.DifferentPerson;
        }

        _samples.Add(new TemplateSample
        {
            Pose = step.Id, Face = a.FaceEmbedding, LeftEye = a.LeftEye, RightEye = a.RightEye, EyeAspectRatio = a.EyeAspectRatio,
        });
        _lastAcceptedAt = timeSeconds;
        if (step.Id == "straight") { _straightPitch.Add(a.Pitch); _straightYaw.Add(a.Yaw); }
        _openEar.Add(a.EyeAspectRatio);
        if (++_inStep >= step.SamplesNeeded) { _step++; _inStep = 0; }
        return IsComplete ? FrameVerdict.Done : FrameVerdict.Accepted;
    }

    private bool PoseFits(string pose, FaceAnalysis a)
    {
        float baseYaw = _straightYaw.Count > 0 ? _straightYaw.Average() : 0f;
        float basePitch = _straightPitch.Count > 0 ? _straightPitch.Average() : a.Pitch;
        float dy = a.Yaw - baseYaw, dp = a.Pitch - basePitch;
        bool otherSideDone = _samples.Any(s => s.Pose == "left");
        float leftSign = otherSideDone ? Math.Sign(_leftYawSign) : 0;
        return pose switch
        {
            // Webcams usually sit above or beside the screen, so "straight" only needs to be roughly frontal;
            // the other poses are measured relative to it.
            "straight" => MathF.Abs(a.Yaw) < 0.25f && (_straightYaw.Count == 0 || MathF.Abs(dy) < 0.08f),
            "left" => MathF.Abs(dy) >= TurnAmount && RememberLeftSign(dy),
            "right" => MathF.Abs(dy) >= TurnAmount && Math.Sign(dy) != leftSign,
            "up" => dp <= -NodAmount,
            "down" => dp >= NodAmount,
            _ => true,
        };
    }

    private float _leftYawSign;
    private bool RememberLeftSign(float dy) { _leftYawSign = dy; return true; }

    public string Describe(FrameVerdict v) => v switch
    {
        FrameVerdict.Accepted => "Got it",
        FrameVerdict.NoFace => "I can't see a face. Sit about an arm's length from the camera.",
        FrameVerdict.MoreThanOneFace => "Only one person should be in view.",
        FrameVerdict.TooBlurry => "Hold still for a moment, the picture is blurry.",
        FrameVerdict.TooDark => "It's too dark. Turn on a light in front of you.",
        FrameVerdict.TooBright => "Too much light behind or on you.",
        FrameVerdict.EyesClosed => "Keep your eyes open.",
        FrameVerdict.WrongPose => CurrentStep?.Instruction ?? "",
        FrameVerdict.TooSoon => CurrentStep?.Instruction ?? "",
        FrameVerdict.DifferentPerson => "That doesn't look like the same person as before.",
        FrameVerdict.Done => "All samples captured.",
        _ => "",
    };

    /// <summary>Builds the template. Call after <see cref="IsComplete"/>; blink calibration values are optional.</summary>
    public FaceTemplate BuildTemplate(float openEyeRatio = 0, float closedEyeRatio = 0)
    {
        if (_samples.Count < 3) throw new InvalidOperationException("Not enough samples yet.");
        var t = new FaceTemplate
        {
            EmbedderId = _embedderId,
            CreatedUtc = DateTime.UtcNow,
            Samples = _samples.ToList(),
            OpenEyeRatio = openEyeRatio > 0 ? openEyeRatio : Median(_openEar),
            ClosedEyeRatio = closedEyeRatio,
        };
        t.SelfDistance = Matcher.SelfConsistency(t.Samples);
        return t;
    }

    private static float Median(List<float> v)
    {
        if (v.Count == 0) return 0;
        var s = v.OrderBy(x => x).ToArray();
        return s[s.Length / 2];
    }
}

/// <summary>Measures open and closed eye ratios while the person blinks a few times.</summary>
public sealed class BlinkCalibration
{
    private readonly List<float> _values = new();
    public void Feed(FaceAnalysis? a) { if (a != null) _values.Add(a.EyeAspectRatio); }
    public int Frames => _values.Count;

    public (float Open, float Closed, bool LooksLikeBlinks) Result()
    {
        if (_values.Count < 8) return (0, 0, false);
        var s = _values.OrderBy(x => x).ToArray();
        float open = s[(int)((s.Length - 1) * 0.75)];
        float closed = s[(int)((s.Length - 1) * 0.05)];
        return (open, closed, closed < open * 0.7f);
    }
}
