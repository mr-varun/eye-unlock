namespace EyeUnlock.Core.Vision;

public static class EmbedderIds
{
    public const string OpenFace = "openface-nn4.small2.v1";
    public const string SFace = "sface-2021dec";

    /// <summary>Default "same person" limit on the squared distance between unit-length embeddings.</summary>
    public static float DefaultFaceThreshold(string id) => id == SFace ? 1.10f : 0.50f;
}
