namespace EyeUnlock.Core.Vision;

/// <summary>A 2D point that does not depend on OpenCV, so the maths can be unit-tested anywhere.</summary>
public readonly record struct P2(float X, float Y)
{
    public static P2 operator +(P2 a, P2 b) => new(a.X + b.X, a.Y + b.Y);
    public static P2 operator -(P2 a, P2 b) => new(a.X - b.X, a.Y - b.Y);
    public static P2 operator *(P2 a, float k) => new(a.X * k, a.Y * k);
    public float Length => MathF.Sqrt(X * X + Y * Y);
    public static float Distance(P2 a, P2 b) => (a - b).Length;
}

/// <summary>
/// Geometry over the 68-point (iBUG 300-W) landmark layout produced by Facemark LBF.
/// Index reference: 30 = nose tip, 33 = nose base, 36-41 = image-left eye, 42-47 = image-right eye.
/// </summary>
public static class Geometry
{
    public const int NoseTip = 30;
    public const int NoseBase = 33;
    public const int LeftEyeStart = 36;   // image-left eye (subject's right eye)
    public const int RightEyeStart = 42;  // image-right eye (subject's left eye)
    public const int LeftEyeOuter = 36;
    public const int RightEyeOuter = 45;

    /// <summary>Eye aspect ratio (Soukupova and Cech, 2016): about 0.25-0.35 when open, under 0.15 when shut.</summary>
    public static float EyeAspectRatio(IReadOnlyList<P2> lm, int start)
    {
        P2 p1 = lm[start], p2 = lm[start + 1], p3 = lm[start + 2], p4 = lm[start + 3], p5 = lm[start + 4], p6 = lm[start + 5];
        float horizontal = P2.Distance(p1, p4);
        if (horizontal < 1e-3f) return 0f;
        return (P2.Distance(p2, p6) + P2.Distance(p3, p5)) / (2f * horizontal);
    }

    public static float MeanEyeAspectRatio(IReadOnlyList<P2> lm) =>
        (EyeAspectRatio(lm, LeftEyeStart) + EyeAspectRatio(lm, RightEyeStart)) / 2f;

    public static P2 Centroid(IReadOnlyList<P2> lm, int start, int count)
    {
        float x = 0, y = 0;
        for (int i = start; i < start + count; i++) { x += lm[i].X; y += lm[i].Y; }
        return new P2(x / count, y / count);
    }

    public static P2 LeftEyeCenter(IReadOnlyList<P2> lm) => Centroid(lm, LeftEyeStart, 6);
    public static P2 RightEyeCenter(IReadOnlyList<P2> lm) => Centroid(lm, RightEyeStart, 6);

    /// <summary>
    /// Rough head pose from landmarks, with in-plane roll removed. Yaw and pitch are the nose tip's
    /// offset from the eye midpoint, in units of the distance between the eyes. Turning the head moves the
    /// nose relative to the eyes; moving or tilting a flat photo mostly does not, which the liveness check uses.
    /// </summary>
    public static (float Yaw, float Pitch, float RollDegrees) Pose(IReadOnlyList<P2> lm)
    {
        P2 l = LeftEyeCenter(lm), r = RightEyeCenter(lm);
        P2 eyeVec = r - l;
        float iod = eyeVec.Length;
        if (iod < 1e-3f) return (0, 0, 0);
        float roll = MathF.Atan2(eyeVec.Y, eyeVec.X);
        P2 mid = (l + r) * 0.5f;
        P2 n = lm[NoseTip] - mid;
        float cos = MathF.Cos(-roll), sin = MathF.Sin(-roll);
        float nx = n.X * cos - n.Y * sin;
        float ny = n.X * sin + n.Y * cos;
        return (nx / iod, ny / iod, roll * 180f / MathF.PI);
    }

    public static float InterOcular(IReadOnlyList<P2> lm) => P2.Distance(LeftEyeCenter(lm), RightEyeCenter(lm));
}
