namespace EyeUnlock.Core.Vision;

/// <summary>Uniform local binary pattern histograms: a light, illumination-tolerant texture descriptor for eye regions.</summary>
public static class Lbp
{
    private static readonly byte[] UniformMap = BuildUniformMap();
    public const int Bins = 59;

    private static byte[] BuildUniformMap()
    {
        var map = new byte[256];
        byte next = 0;
        for (int i = 0; i < 256; i++)
        {
            int transitions = 0;
            for (int b = 0; b < 8; b++)
            {
                int a = (i >> b) & 1, c = (i >> ((b + 1) % 8)) & 1;
                if (a != c) transitions++;
            }
            map[i] = transitions <= 2 ? next++ : (byte)58;
        }
        return map;
    }

    /// <summary>
    /// Descriptor of a grayscale patch (row-major, width x height) split into cellsX x cellsY cells.
    /// The result is square-rooted (Hellinger) and scaled to unit length, so a dot product is a similarity in [0,1].
    /// </summary>
    public static float[] Describe(byte[] gray, int width, int height, int cellsX, int cellsY)
    {
        if (gray.Length != width * height) throw new ArgumentException("Patch size mismatch");
        var hist = new float[cellsX * cellsY * Bins];
        for (int y = 1; y < height - 1; y++)
        {
            int cy = Math.Min(cellsY - 1, (y * cellsY) / height);
            for (int x = 1; x < width - 1; x++)
            {
                int cx = Math.Min(cellsX - 1, (x * cellsX) / width);
                byte c = gray[y * width + x];
                int code = 0;
                code |= (gray[(y - 1) * width + (x - 1)] >= c ? 1 : 0) << 7;
                code |= (gray[(y - 1) * width + x] >= c ? 1 : 0) << 6;
                code |= (gray[(y - 1) * width + (x + 1)] >= c ? 1 : 0) << 5;
                code |= (gray[y * width + (x + 1)] >= c ? 1 : 0) << 4;
                code |= (gray[(y + 1) * width + (x + 1)] >= c ? 1 : 0) << 3;
                code |= (gray[(y + 1) * width + x] >= c ? 1 : 0) << 2;
                code |= (gray[(y + 1) * width + (x - 1)] >= c ? 1 : 0) << 1;
                code |= (gray[y * width + (x - 1)] >= c ? 1 : 0);
                hist[(cy * cellsX + cx) * Bins + UniformMap[code]] += 1f;
            }
        }
        double norm = 0;
        for (int i = 0; i < hist.Length; i++) { hist[i] = MathF.Sqrt(hist[i]); norm += hist[i] * hist[i]; }
        float inv = norm > 0 ? (float)(1.0 / Math.Sqrt(norm)) : 0f;
        for (int i = 0; i < hist.Length; i++) hist[i] *= inv;
        return hist;
    }
}
