namespace EyeUnlock.Core.Vision;

/// <summary>The three model files the engine needs. They ship in the "models" folder next to the program.</summary>
public sealed record ModelFiles(string Detector, string Embedder, string Landmarks, string? SFace = null)
{
    /// <summary>Optional, stronger embedder. If this file is in the models folder it is used instead of OpenFace.</summary>
    public const string SFaceName = "face_recognition_sface_2021dec.onnx";
    public const string DetectorName = "yunet_n_640_640.onnx";
    public const string EmbedderName = "openface.nn4.small2.v1.t7";
    public const string LandmarksName = "lbfmodel.yaml";

    public static ModelFiles InFolder(string folder) => new(
        Path.Combine(folder, DetectorName),
        Path.Combine(folder, EmbedderName),
        Path.Combine(folder, LandmarksName),
        Path.Combine(folder, SFaceName));

    /// <summary>Looks in ./models next to the executable, then walks up a few folders (for running from source).</summary>
    public static ModelFiles Locate(string? explicitFolder = null)
    {
        if (!string.IsNullOrEmpty(explicitFolder)) return InFolder(explicitFolder);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "models");
            if (File.Exists(Path.Combine(candidate, DetectorName))) return InFolder(candidate);
        }
        throw new FileNotFoundException("Could not find the 'models' folder with " + DetectorName);
    }

    public void EnsureExist()
    {
        foreach (var f in new[] { Detector, Embedder, Landmarks })
            if (!File.Exists(f)) throw new FileNotFoundException("Model file missing: " + f, f);
    }
}
