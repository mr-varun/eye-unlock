using System.Text.Json;
using EyeUnlock.Core.Vision;

namespace EyeUnlock.Core.Matching;

public sealed class TemplateSample
{
    public string Pose { get; set; } = "";
    public float[] Face { get; set; } = Array.Empty<float>();
    public float[] LeftEye { get; set; } = Array.Empty<float>();
    public float[] RightEye { get; set; } = Array.Empty<float>();
    public float EyeAspectRatio { get; set; }
}

/// <summary>What enrolment produces: several samples of one person's face and eyes. Never contains a photo.</summary>
public sealed class FaceTemplate
{
    public int Version { get; set; } = 1;
    public string EmbedderId { get; set; } = EmbedderIds.OpenFace;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public List<TemplateSample> Samples { get; set; } = new();
    /// <summary>Typical eye aspect ratio with eyes open, measured during enrolment (0 if unknown).</summary>
    public float OpenEyeRatio { get; set; }
    /// <summary>Typical eye aspect ratio during a blink, measured during enrolment (0 if unknown).</summary>
    public float ClosedEyeRatio { get; set; }
    /// <summary>Largest distance between a sample and its nearest other sample: how consistent enrolment was.</summary>
    public float SelfDistance { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static FaceTemplate FromJson(string json) =>
        JsonSerializer.Deserialize<FaceTemplate>(json, Json) ?? throw new InvalidDataException("Empty template");

    public void Validate()
    {
        if (Samples.Count < 3) throw new InvalidDataException("A template needs at least 3 samples.");
        int len = Samples[0].Face.Length;
        if (len == 0 || Samples.Any(s => s.Face.Length != len)) throw new InvalidDataException("Template samples are inconsistent.");
    }
}
