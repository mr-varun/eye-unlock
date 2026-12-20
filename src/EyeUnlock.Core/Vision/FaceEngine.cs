using OpenCvSharp;
using OpenCvSharp.Dnn;
using OpenCvSharp.Face;

namespace EyeUnlock.Core.Vision;

/// <summary>
/// Finds the main face in a frame and turns it into numbers we can compare:
/// YuNet detects faces, Facemark LBF places 68 landmarks, OpenFace (nn4.small2) gives a 128-number face embedding,
/// and an LBP texture descriptor summarises each eye region. Not thread-safe: use one engine per thread.
/// </summary>
public sealed class FaceEngine : IFaceAnalyzer, IDisposable
{
    private const int DetectWidth = 320;
    private const int EyePatchW = 64, EyePatchH = 32;
    private readonly ModelFiles _models;
    private readonly Net _embedder;
    private readonly FacemarkLBF _facemark;
    private FaceDetectorYN? _detector;
    private Size _detectorSize;

    // OpenFace alignment target for the outer eye corners and nose base in a 96x96 crop
    // (OpenFace's MINMAX_TEMPLATE for landmarks 36, 45 and 33, scaled to 96 pixels).
    private static readonly Point2f[] OpenFaceTarget =
    {
        new(18.64f, 16.25f), new(75.73f, 15.18f), new(47.52f, 49.39f)
    };

    // ArcFace / SFace 112x112 alignment target for YuNet's five points (eyes, nose tip, mouth corners).
    private static readonly Point2f[] SFaceTarget =
    {
        new(38.2946f, 51.6963f), new(73.5318f, 51.5014f), new(56.0252f, 71.7366f),
        new(41.5493f, 92.3655f), new(70.7299f, 92.2041f)
    };

    /// <summary>Which embedding model is in use. Templates record it, because embeddings from different models can't be compared.</summary>
    public string EmbedderId { get; }

    public float MinFaceFraction { get; set; } = 0.12f;

    public FaceEngine(ModelFiles models)
    {
        models.EnsureExist();
        _models = models;
        if (models.SFace != null && File.Exists(models.SFace))
        {
            _embedder = CvDnn.ReadNetFromOnnx(models.SFace) ?? throw new InvalidOperationException("Could not load SFace");
            EmbedderId = EmbedderIds.SFace;
        }
        else
        {
            _embedder = CvDnn.ReadNetFromTorch(models.Embedder) ?? throw new InvalidOperationException("Could not load OpenFace");
            EmbedderId = EmbedderIds.OpenFace;
        }
        _facemark = FacemarkLBF.Create();
        _facemark.LoadModel(models.Landmarks);
    }

    private FaceDetectorYN Detector(Size size)
    {
        if (_detector == null || _detectorSize != size)
        {
            _detector?.Dispose();
            _detector = FaceDetectorYN.Create(_models.Detector, "", size, 0.75f, 0.3f, 50, Backend.OPENCV, Target.CPU);
            _detectorSize = size;
        }
        return _detector;
    }

    /// <summary>Analyses the largest face in a BGR frame. Returns null when no usable face is found.</summary>
    public FaceAnalysis? Analyze(Mat bgr)
    {
        if (bgr.Empty()) return null;
        double scale = (double)DetectWidth / bgr.Width;
        var small = new Size(DetectWidth, Math.Max(16, (int)Math.Round(bgr.Height * scale)));
        using var resized = bgr.Resize(small);
        using var faces = new Mat();
        Detector(small).Detect(resized, faces);
        if (faces.Rows == 0) return null;

        int best = 0; float bestArea = 0;
        for (int i = 0; i < faces.Rows; i++)
        {
            float area = faces.At<float>(i, 2) * faces.At<float>(i, 3);
            if (area > bestArea) { bestArea = area; best = i; }
        }
        float fx = (float)(faces.At<float>(best, 0) / scale), fy = (float)(faces.At<float>(best, 1) / scale);
        float fw = (float)(faces.At<float>(best, 2) / scale), fh = (float)(faces.At<float>(best, 3) / scale);
        float score = faces.At<float>(best, 14);
        var five = new Point2f[5];
        for (int k = 0; k < 5; k++)
            five[k] = new Point2f((float)(faces.At<float>(best, 4 + 2 * k) / scale), (float)(faces.At<float>(best, 5 + 2 * k) / scale));
        if (fw < bgr.Width * MinFaceFraction) return null; // too far away

        var faceRect = new Rect((int)fx, (int)fy, (int)fw, (int)fh).Intersect(new Rect(0, 0, bgr.Width, bgr.Height));
        if (faceRect.Width < 20 || faceRect.Height < 20) return null;

        using var gray = bgr.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var rects = InputArray.Create(new[] { faceRect });
        if (!_facemark.Fit(bgr, rects, out Point2f[][] all) || all.Length == 0 || all[0].Length != 68) return null;
        var lm = all[0].Select(p => new P2(p.X, p.Y)).ToArray();

        float[] embedding = EmbedderId == EmbedderIds.SFace ? EmbedSFace(bgr, five) : Embed(bgr, lm);
        float[] leftEye = DescribeEye(gray, lm, Geometry.LeftEyeStart);
        float[] rightEye = DescribeEye(gray, lm, Geometry.RightEyeStart);
        var (yaw, pitch, roll) = Geometry.Pose(lm);

        float sharp, bright;
        using (var roi = new Mat(gray, faceRect))
        using (var lap = new Mat())
        {
            Cv2.Laplacian(roi, lap, MatType.CV_64F);
            Cv2.MeanStdDev(lap, out _, out var sd);
            sharp = (float)(sd.Val0 * sd.Val0);
            bright = (float)Cv2.Mean(roi).Val0;
        }

        return new FaceAnalysis
        {
            FaceCount = faces.Rows,
            X = faceRect.X, Y = faceRect.Y, Width = faceRect.Width, Height = faceRect.Height,
            DetectorScore = score,
            Landmarks = lm,
            FaceEmbedding = embedding,
            LeftEye = leftEye, RightEye = rightEye,
            EyeAspectRatio = Geometry.MeanEyeAspectRatio(lm),
            Yaw = yaw, Pitch = pitch, Roll = roll,
            Sharpness = sharp, Brightness = bright,
        };
    }

    private float[] Embed(Mat bgr, P2[] lm)
    {
        var src = new[]
        {
            new Point2f(lm[Geometry.LeftEyeOuter].X, lm[Geometry.LeftEyeOuter].Y),
            new Point2f(lm[Geometry.RightEyeOuter].X, lm[Geometry.RightEyeOuter].Y),
            new Point2f(lm[Geometry.NoseBase].X, lm[Geometry.NoseBase].Y),
        };
        using var m = Cv2.GetAffineTransform(src, OpenFaceTarget);
        using var aligned = new Mat();
        Cv2.WarpAffine(bgr, aligned, m, new Size(96, 96), InterpolationFlags.Linear, BorderTypes.Replicate);
        using var blob = CvDnn.BlobFromImage(aligned, 1.0 / 255, new Size(96, 96), new Scalar(0, 0, 0), swapRB: true, crop: false);
        _embedder.SetInput(blob);
        using var output = _embedder.Forward();
        var v = new float[output.Cols];
        for (int i = 0; i < v.Length; i++) v[i] = output.At<float>(0, i);
        return VectorMath.Normalize(v);
    }

    private float[] EmbedSFace(Mat bgr, Point2f[] five)
    {
        using var src = InputArray.Create(five);
        using var dst = InputArray.Create(SFaceTarget);
        using var m = Cv2.EstimateAffinePartial2D(src, dst);
        if (m == null || m.Empty()) return new float[128];
        using var aligned = new Mat();
        Cv2.WarpAffine(bgr, aligned, m, new Size(112, 112), InterpolationFlags.Linear, BorderTypes.Constant);
        using var blob = CvDnn.BlobFromImage(aligned, 1.0, new Size(112, 112), new Scalar(0, 0, 0), swapRB: true, crop: false);
        _embedder.SetInput(blob);
        using var output = _embedder.Forward();
        using var flat = output.Reshape(1, 1);
        var v = new float[flat.Cols];
        for (int i = 0; i < v.Length; i++) v[i] = flat.At<float>(0, i);
        return VectorMath.Normalize(v);
    }

    /// <summary>Cuts out one eye, levelled along its corners, and describes its texture.</summary>
    private static float[] DescribeEye(Mat gray, P2[] lm, int start)
    {
        P2 a = lm[start], b = lm[start + 3];
        P2 c = Geometry.Centroid(lm, start, 6);
        float width = P2.Distance(a, b);
        if (width < 4) return new float[4 * 2 * Lbp.Bins];
        double angle = Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI;
        double cropW = width * 1.7, scale = EyePatchW / cropW;
        using var rot = Cv2.GetRotationMatrix2D(new Point2f(c.X, c.Y), angle, scale);
        // move the eye centre to the middle of the patch
        rot.Set(0, 2, rot.At<double>(0, 2) + EyePatchW / 2.0 - c.X);
        rot.Set(1, 2, rot.At<double>(1, 2) + EyePatchH / 2.0 - c.Y);
        using var patch = new Mat();
        Cv2.WarpAffine(gray, patch, rot, new Size(EyePatchW, EyePatchH), InterpolationFlags.Linear, BorderTypes.Replicate);
        using var clahe = Cv2.CreateCLAHE(2.0, new Size(4, 2));
        using var eq = new Mat();
        clahe.Apply(patch, eq);
        eq.GetArray(out byte[] pixels);
        return Lbp.Describe(pixels, EyePatchW, EyePatchH, 4, 2);
    }

    public void Dispose()
    {
        _detector?.Dispose();
        _facemark.Dispose();
        _embedder.Dispose();
    }
}
