using EyeUnlock.Core.Vision;

namespace EyeUnlock.Core.Matching;

public sealed record MatchResult(bool IsMatch, float FaceDistance, float FaceThreshold, float EyeSimilarity, float EyeThreshold, string Reason)
{
    public bool FacePassed => FaceDistance <= FaceThreshold;
    public bool EyesPassed => EyeSimilarity >= EyeThreshold;
}

/// <summary>Compares a live face against an enrolled template. Both the face and the eye regions must agree.</summary>
public sealed class Matcher
{
    private readonly FaceTemplate _template;
    public float FaceThreshold { get; }
    public float EyeThreshold { get; }

    public Matcher(FaceTemplate template, EyeUnlockSettings settings)
    {
        template.Validate();
        _template = template;
        FaceThreshold = EmbedderIds.DefaultFaceThreshold(template.EmbedderId) * settings.Strictness;
        EyeThreshold = settings.EyeThreshold;
    }

    public MatchResult Match(FaceProbe probe, string probeEmbedderId)
    {
        if (probeEmbedderId != _template.EmbedderId)
            return new MatchResult(false, float.MaxValue, FaceThreshold, 0, EyeThreshold, "The face model changed since enrolment. Please enrol again.");
        if (probe.Face.Length != _template.Samples[0].Face.Length)
            return new MatchResult(false, float.MaxValue, FaceThreshold, 0, EyeThreshold, "Probe has the wrong size.");

        // Mean of the 3 closest samples: steadier than the single closest one, and one lucky sample can't carry it.
        var faceDistances = _template.Samples.Select(s => VectorMath.SquaredDistance(s.Face, probe.Face)).OrderBy(d => d).ToArray();
        int k = Math.Min(3, faceDistances.Length);
        float face = faceDistances.Take(k).Average();

        float eyes = 0;
        if (probe.LeftEye.Length > 0 && _template.Samples[0].LeftEye.Length == probe.LeftEye.Length)
        {
            var eyeSims = _template.Samples
                .Select(s => (VectorMath.Dot(s.LeftEye, probe.LeftEye) + VectorMath.Dot(s.RightEye, probe.RightEye)) / 2f)
                .OrderByDescending(v => v).ToArray();
            eyes = eyeSims.Take(k).Average();
        }

        bool faceOk = face <= FaceThreshold, eyesOk = eyes >= EyeThreshold;
        string reason = faceOk && eyesOk ? "Match" : !faceOk ? "Face doesn't match" : "Eyes don't match";
        return new MatchResult(faceOk && eyesOk, face, FaceThreshold, eyes, EyeThreshold, reason);
    }

    /// <summary>For enrolment feedback: the largest nearest-neighbour distance among the template's own samples.</summary>
    public static float SelfConsistency(IReadOnlyList<TemplateSample> samples)
    {
        if (samples.Count < 2) return 0;
        float worst = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            float nearest = float.MaxValue;
            for (int j = 0; j < samples.Count; j++)
                if (i != j) nearest = Math.Min(nearest, VectorMath.SquaredDistance(samples[i].Face, samples[j].Face));
            worst = Math.Max(worst, nearest);
        }
        return worst;
    }
}
