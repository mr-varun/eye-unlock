namespace EyeUnlock.Core.Vision;

public static class VectorMath
{
    public static float Dot(float[] a, float[] b)
    {
        if (a.Length != b.Length) throw new ArgumentException("Vector length mismatch");
        double s = 0;
        for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
        return (float)s;
    }

    public static float SquaredDistance(float[] a, float[] b)
    {
        if (a.Length != b.Length) throw new ArgumentException("Vector length mismatch");
        double s = 0;
        for (int i = 0; i < a.Length; i++) { double d = a[i] - b[i]; s += d * d; }
        return (float)s;
    }

    public static float[] Normalize(float[] v)
    {
        double n = 0;
        foreach (var x in v) n += x * x;
        n = Math.Sqrt(n);
        var r = new float[v.Length];
        if (n < 1e-12) return r;
        for (int i = 0; i < v.Length; i++) r[i] = (float)(v[i] / n);
        return r;
    }
}
