using OpenCvSharp;

namespace EyeUnlock.Core.Vision;

/// <summary>Turns a frame into a face analysis. FaceEngine is the real one; tests can script their own.</summary>
public interface IFaceAnalyzer
{
    string EmbedderId { get; }
    FaceAnalysis? Analyze(Mat bgr);
}
