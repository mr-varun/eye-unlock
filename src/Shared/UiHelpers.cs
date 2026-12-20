using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using EyeUnlock.Core.Vision;
using OpenCvSharp;

namespace EyeUnlock.Ui;

/// <summary>Shared by the setup and tray apps.</summary>
public static class UiHelpers
{
    /// <summary>Copies a BGR Mat into a new 24-bit Bitmap, mirrored so the preview behaves like a mirror.</summary>
    public static Bitmap ToBitmap(Mat bgr, bool mirror)
    {
        using var flipped = mirror ? bgr.Flip(FlipMode.Y) : bgr.Clone();
        using var src = flipped.IsContinuous() ? flipped : flipped.Clone();
        var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
        var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            int rowBytes = src.Width * 3;
            var row = new byte[rowBytes];
            for (int y = 0; y < src.Height; y++)
            {
                Marshal.Copy(src.Data + y * (int)src.Step(), row, 0, rowBytes);
                Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, rowBytes);
            }
        }
        finally { bmp.UnlockBits(data); }
        return bmp;
    }

    /// <summary>Draws the face box and landmarks over a (mirrored) preview.</summary>
    public static void DrawOverlay(Bitmap bmp, FaceAnalysis? a, bool mirror, Color color)
    {
        if (a == null) return;
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float X(float x) => mirror ? bmp.Width - x : x;
        using var pen = new Pen(color, 2);
        float left = mirror ? bmp.Width - a.X - a.Width : a.X;
        g.DrawRectangle(pen, left, a.Y, a.Width, a.Height);
        using var dot = new SolidBrush(Color.FromArgb(200, color));
        for (int i = 36; i < 48; i++) g.FillEllipse(dot, X(a.Landmarks[i].X) - 1.5f, a.Landmarks[i].Y - 1.5f, 3, 3);
        var n = a.Landmarks[Geometry.NoseTip];
        g.FillEllipse(dot, X(n.X) - 2, n.Y - 2, 4, 4);
    }

    /// <summary>The eye icon used by the tray and the windows.</summary>
    public static Icon EyeIcon(int size = 32, Color? accent = null)
    {
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            float s = size / 32f;
            using var white = new SolidBrush(Color.White);
            using var outline = new Pen(Color.FromArgb(30, 30, 30), 1.5f * s);
            using var path = new GraphicsPath();
            path.AddBezier(2 * s, 16 * s, 9 * s, 5 * s, 23 * s, 5 * s, 30 * s, 16 * s);
            path.AddBezier(30 * s, 16 * s, 23 * s, 27 * s, 9 * s, 27 * s, 2 * s, 16 * s);
            g.FillPath(white, path);
            g.DrawPath(outline, path);
            using var iris = new SolidBrush(accent ?? Color.FromArgb(0, 120, 212));
            g.FillEllipse(iris, 10 * s, 9 * s, 12 * s, 12 * s);
            using var pupil = new SolidBrush(Color.Black);
            g.FillEllipse(pupil, 13.5f * s, 12.5f * s, 5 * s, 5 * s);
        }
        IntPtr h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);
}
