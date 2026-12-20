namespace EyeUnlock.Core.Vision;

/// <summary>Everything the engine extracts from one camera frame for the most prominent face.</summary>
public sealed class FaceAnalysis
{
    public required int FaceCount { get; init; }
    public required float X { get; init; }
    public required float Y { get; init; }
    public required float Width { get; init; }
    public required float Height { get; init; }
    public required float DetectorScore { get; init; }
    public required P2[] Landmarks { get; init; }
    /// <summary>128-number face embedding (unit length).</summary>
    public required float[] FaceEmbedding { get; init; }
    /// <summary>Texture descriptors of the two eye regions (unit length).</summary>
    public required float[] LeftEye { get; init; }
    public required float[] RightEye { get; init; }
    public required float EyeAspectRatio { get; init; }
    public required float Yaw { get; init; }
    public required float Pitch { get; init; }
    public required float Roll { get; init; }
    /// <summary>Variance of the Laplacian over the face: low means blurry.</summary>
    public required float Sharpness { get; init; }
    /// <summary>Mean brightness of the face, 0-255.</summary>
    public required float Brightness { get; init; }

    public FaceProbe ToProbe() => new() { Face = FaceEmbedding, LeftEye = LeftEye, RightEye = RightEye };
}

/// <summary>The part of an analysis that is compared against the enrolled template.</summary>
public sealed class FaceProbe
{
    public float[] Face { get; set; } = Array.Empty<float>();
    public float[] LeftEye { get; set; } = Array.Empty<float>();
    public float[] RightEye { get; set; } = Array.Empty<float>();
}
