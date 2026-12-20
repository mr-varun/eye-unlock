using EyeUnlock.Core;
using EyeUnlock.Core.Auth;
using OpenCvSharp;

namespace EyeUnlock.Core.Tests;

public class AnyCameraTests
{
    private sealed class FakeCamera : IFrameSource
    {
        public bool Dead, Disposed; public byte Brightness = 120;
        public Mat? Read() => Dead ? null : new Mat(4, 4, MatType.CV_8UC3, new Scalar(Brightness, Brightness, Brightness));
        public void Dispose() => Disposed = true;
    }

    private readonly Dictionary<int, FakeCamera> _connected = new();
    private double _now;
    private int _opens;

    private AnyCameraFrameSource Create(int first = 0) => new(i =>
    {
        _opens++;
        if (!_connected.TryGetValue(i, out var c)) throw new InvalidOperationException("no camera " + i);
        c.Disposed = false;
        return c;
    }, first, clock: () => _now);

    private void Watch(AnyCameraFrameSource s, double seconds, bool face)
    {
        for (double end = _now + seconds; _now < end; _now += 0.1) { using var f = s.Read(); if (f != null) s.Report(face); }
    }

    [Fact]
    public void UsesTheOnlyCamera_WhateverItsNumber()
    {
        _connected[3] = new();
        using var s = Create();
        Assert.Equal(3, s.CurrentIndex);
    }

    [Fact]
    public void NoCamera_Throws() => Assert.Throws<InvalidOperationException>(() => Create());

    [Fact]
    public void SkipsADarkCamera_ButUsesItWhenNothingElseWorks()
    {
        _connected[0] = new() { Brightness = 2 };
        using (var s = Create()) Assert.Equal(0, s.CurrentIndex);
        _connected[1] = new();
        using (var s = Create()) Assert.Equal(1, s.CurrentIndex);
    }

    [Fact]
    public void MovesOn_WhenNoFaceIsSeen_AndStaysWhereTheFaceIs()
    {
        _connected[0] = new(); _connected[1] = new();
        using var s = Create();
        Watch(s, 2.5, face: false);
        Assert.Equal(1, s.CurrentIndex);
        Assert.True(_connected[0].Disposed);
        Watch(s, 10, face: true);
        Assert.Equal(1, s.CurrentIndex);
    }

    [Fact]
    public void OneCamera_StaysOpen_AndDoesNotRescanAllTheTime()
    {
        _connected[0] = new();
        using var s = Create();
        Watch(s, 20, face: false);
        Assert.Equal(0, s.CurrentIndex);
        Assert.False(_connected[0].Disposed);
        Assert.InRange(_opens, 5, 1 + 4 * 4);
    }

    [Fact]
    public void DoesNotMoveToADarkCamera()
    {
        // otherwise the tray would see "too dark" now and then, and never lock
        _connected[0] = new(); _connected[1] = new() { Brightness = 2 };
        using var s = Create();
        Watch(s, 20, face: false);
        Assert.Equal(0, s.CurrentIndex);
    }

    [Fact]
    public void Unplugged_SwitchesToAnother_AndRecoversAfterReplugging()
    {
        var first = _connected[0] = new(); _connected[1] = new();
        using var s = Create();
        first.Dead = true; _connected.Remove(0);
        Watch(s, 2, face: true);
        Assert.Equal(1, s.CurrentIndex);

        _connected[1].Dead = true; _connected.Remove(1);
        Watch(s, 3, face: true);
        _connected[2] = new();
        Watch(s, 8, face: true);
        Assert.Equal(2, s.CurrentIndex);
    }

    [Fact]
    public void AnyCamera_IsTheDefault_AndSurvivesClamping()
    {
        Assert.Equal(EyeUnlockSettings.AnyCamera, new EyeUnlockSettings().Clamp().CameraIndex);
        Assert.Equal(9, new EyeUnlockSettings { CameraIndex = 50 }.Clamp().CameraIndex);
    }
}
