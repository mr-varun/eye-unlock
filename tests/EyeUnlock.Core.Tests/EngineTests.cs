using EyeUnlock.Core;
using EyeUnlock.Core.Auth;
using EyeUnlock.Core.Enrollment;
using EyeUnlock.Core.Vision;
using OpenCvSharp;

namespace EyeUnlock.Core.Tests;

/// <summary>
/// Runs the real models on real photos. The photos are not shipped: run scripts/get-test-faces.sh (or .ps1)
/// to fetch a few from OpenCV's test data. Without them these tests are reported as skipped.
/// </summary>
public class EngineTests : IDisposable
{
    internal static readonly string Faces = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "TestData", "faces");
    private readonly FaceEngine? _engine;

    internal static bool HavePhotos => Directory.Exists(Faces) && Directory.GetFiles(Faces, "*.jpg").Length >= 4
        && File.Exists(Path.Combine(Faces, "grace_hopper_227.png"));

    public EngineTests()
    {
        if (HavePhotos)
            _engine = new FaceEngine(ModelFiles.Locate());
    }

    public void Dispose() => _engine?.Dispose();

    private static Mat Load(string name) { using var m = Cv2.ImRead(Path.Combine(Faces, name)); return m.Resize(new Size(), 2, 2); }

    private static Mat Variant(Mat src, int i)
    {
        var dst = new Mat();
        switch (i % 6)
        {
            case 0: src.ConvertTo(dst, -1, 1.0, 0); break;
            case 1: src.ConvertTo(dst, -1, 1.15, 20); break;
            case 2: src.ConvertTo(dst, -1, 0.85, -15); break;
            case 3:
                using (var r = Cv2.GetRotationMatrix2D(new Point2f(src.Width / 2f, src.Height / 2f), 6, 1.0)) Cv2.WarpAffine(src, dst, r, src.Size(), InterpolationFlags.Linear, BorderTypes.Replicate);
                break;
            case 4:
                using (var r = Cv2.GetRotationMatrix2D(new Point2f(src.Width / 2f, src.Height / 2f), -5, 0.92)) Cv2.WarpAffine(src, dst, r, src.Size(), InterpolationFlags.Linear, BorderTypes.Replicate);
                break;
            default:
                Cv2.GaussianBlur(src, dst, new Size(3, 3), 0.8);
                using (var noise = new Mat(src.Size(), src.Type())) { Cv2.Randn(noise, new Scalar(0, 0, 0), new Scalar(6, 6, 6)); Cv2.Add(dst, noise, dst); }
                break;
        }
        return dst;
    }

    [PhotoFact]
    public void FindsOneFaceInEachPhoto()
    {
        foreach (var f in Directory.GetFiles(Faces).Where(f => f.EndsWith(".jpg") || f.EndsWith(".png")))
        {
            using var img = Load(Path.GetFileName(f));
            var a = _engine!.Analyze(img);
            Assert.NotNull(a);
            Assert.Equal(68, a!.Landmarks.Length);
            Assert.Equal(128, a.FaceEmbedding.Length);
            Assert.InRange(a.EyeAspectRatio, 0.15f, 0.5f);
        }
    }

    [PhotoFact]
    public void SamePhotoVariants_AreClose_DifferentPeopleAreFar()
    {
        using var u = Load("Alvaro_Uribe_0028.jpg");
        var baseA = _engine!.Analyze(u)!;
        for (int i = 1; i < 6; i++)
        {
            using var v = Variant(u, i);
            var a = _engine!.Analyze(v);
            Assert.NotNull(a);
            Assert.True(VectorMath.SquaredDistance(baseA.FaceEmbedding, a!.FaceEmbedding) < 0.25f, $"variant {i}");
        }
        using var g = Load("grace_hopper_227.png");
        var ga = _engine!.Analyze(g)!;
        Assert.True(VectorMath.SquaredDistance(baseA.FaceEmbedding, ga.FaceEmbedding) > 0.9f);
    }

    private FaceTemplateAndSettings EnrolFromVariants(string photo)
    {
        var session = new EnrollmentSession(_engine!.EmbedderId, new[] { new PoseStep("any", "Look at the camera", 6) }) { MinSpacingSeconds = 0 };
        using var src = Load(photo);
        for (int i = 0; i < 12 && !session.IsComplete; i++)
        {
            using var v = Variant(src, i);
            session.Feed(_engine!.Analyze(v), i);
        }
        Assert.True(session.IsComplete);
        return new(session.BuildTemplate(), new EyeUnlockSettings { SignInTimeoutSeconds = 5, RequiredMatchingFrames = 3 });
    }

    private sealed record FaceTemplateAndSettings(Matching.FaceTemplate Template, EyeUnlockSettings Settings);

    private ImageSequenceFrameSource Frames(string photo, int offset) =>
        new(Enumerable.Range(0, 6).Select(i => (Func<Mat>)(() => { using var s = Load(photo); return Variant(s, i + offset); })).ToList()) { Loop = true };

    [PhotoFact]
    public void EndToEnd_EnrolledPersonUnlocks_WithLivenessOff()
    {
        var (t, s) = EnrolFromVariants("Alvaro_Uribe_0028.jpg");
        s.Liveness = LivenessMode.Off;
        var r = new Authenticator(_engine!, t, s).Run(Frames("Alvaro_Uribe_0028.jpg", 3), null, CancellationToken.None, n => n / 15.0);
        Assert.Equal(AuthOutcome.Success, r.Outcome);
    }

    [PhotoFact]
    public void EndToEnd_StrangerIsRejected()
    {
        var (t, s) = EnrolFromVariants("Alvaro_Uribe_0028.jpg");
        s.Liveness = LivenessMode.Off;
        foreach (var stranger in new[] { "grace_hopper_227.png", "Aaron_Tippin_0001.jpg", "Jose_Luis_Rodriguez_Zapatero_0001.jpg" })
        {
            var r = new Authenticator(_engine!, t, s).Run(Frames(stranger, 0), null, CancellationToken.None, n => n / 15.0);
            Assert.NotEqual(AuthOutcome.Success, r.Outcome);
        }
    }

    [PhotoTheory]
    [InlineData(LivenessMode.BlinkOnly)]
    [InlineData(LivenessMode.BlinkOrHeadTurn)]
    public void EndToEnd_PhotoOfEnrolledPerson_MovedAround_FailsLiveness(LivenessMode mode)
    {
        var (t, s) = EnrolFromVariants("Alvaro_Uribe_0028.jpg");
        s.Liveness = mode;
        var r = new Authenticator(_engine!, t, s).Run(Frames("Alvaro_Uribe_0028.jpg", 3), null, CancellationToken.None, n => n / 15.0);
        Assert.Equal(AuthOutcome.TimedOut, r.Outcome);
        Assert.True(r.LastMatch!.IsMatch); // the face matched, but no blink was seen
    }
}

/// <summary>A test that is skipped, not passed, when the face photos are missing.</summary>
public sealed class PhotoFactAttribute : FactAttribute
{
    internal const string Reason = "Face photos missing: run scripts/get-test-faces.ps1 (or .sh)";
    public PhotoFactAttribute() { if (!EngineTests.HavePhotos) Skip = Reason; }
}

public sealed class PhotoTheoryAttribute : TheoryAttribute
{
    public PhotoTheoryAttribute() { if (!EngineTests.HavePhotos) Skip = PhotoFactAttribute.Reason; }
}
