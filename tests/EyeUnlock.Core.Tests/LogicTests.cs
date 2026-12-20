using System.IO.Pipes;
using EyeUnlock.Core;
using EyeUnlock.Core.Auth;
using EyeUnlock.Core.Ipc;
using EyeUnlock.Core.Liveness;
using EyeUnlock.Core.Matching;
using EyeUnlock.Core.Presence;
using EyeUnlock.Core.Storage;
using EyeUnlock.Core.Vision;

namespace EyeUnlock.Core.Tests;

public class GeometryTests
{
    private static P2[] Face(float eyeOpen, float noseDx = 0)
    {
        var lm = new P2[68];
        for (int i = 0; i < 68; i++) lm[i] = new P2(50, 50);
        void Eye(int s, float cx)
        {
            lm[s] = new(cx - 10, 40); lm[s + 3] = new(cx + 10, 40);
            lm[s + 1] = new(cx - 3, 40 - eyeOpen); lm[s + 2] = new(cx + 3, 40 - eyeOpen);
            lm[s + 5] = new(cx - 3, 40 + eyeOpen); lm[s + 4] = new(cx + 3, 40 + eyeOpen);
        }
        Eye(36, 30); Eye(42, 70);
        lm[30] = new(50 + noseDx, 60);
        return lm;
    }

    [Fact]
    public void EyeAspectRatio_MatchesFormula()
    {
        // vertical 2*3=6 twice, horizontal 20: (6+6)/(2*20) = 0.3
        Assert.Equal(0.3f, Geometry.MeanEyeAspectRatio(Face(3)), 3);
        Assert.Equal(0.05f, Geometry.MeanEyeAspectRatio(Face(0.5f)), 3);
    }

    [Fact]
    public void Pose_YawFollowsNose_AndIgnoresRoll()
    {
        var (yaw0, pitch0, roll0) = Geometry.Pose(Face(3));
        Assert.Equal(0f, yaw0, 3);
        Assert.Equal(0.5f, pitch0, 3); // nose 20 px below eye line, eyes 40 px apart
        Assert.Equal(0f, roll0, 3);
        var (yaw1, _, _) = Geometry.Pose(Face(3, noseDx: 8));
        Assert.Equal(0.2f, yaw1, 3);

        // rotate the whole face 20 degrees: yaw and pitch should stay the same
        var rotated = Face(3, 8).Select(p =>
        {
            double a = 20 * Math.PI / 180, dx = p.X - 50, dy = p.Y - 50;
            return new P2((float)(50 + dx * Math.Cos(a) - dy * Math.Sin(a)), (float)(50 + dx * Math.Sin(a) + dy * Math.Cos(a)));
        }).ToArray();
        var (yawR, pitchR, rollR) = Geometry.Pose(rotated);
        Assert.Equal(0.2f, yawR, 3);
        Assert.Equal(0.5f, pitchR, 3);
        Assert.Equal(20f, rollR, 1);
    }

    [Fact]
    public void Lbp_IsUnitLength_AndSelfSimilar()
    {
        var rnd = new Random(1);
        var px = new byte[64 * 32]; rnd.NextBytes(px);
        var d = Lbp.Describe(px, 64, 32, 4, 2);
        Assert.Equal(4 * 2 * Lbp.Bins, d.Length);
        Assert.Equal(1f, VectorMath.Dot(d, d), 3);
        var other = new byte[64 * 32]; for (int i = 0; i < other.Length; i++) other[i] = (byte)(i % 64 * 4);
        Assert.True(VectorMath.Dot(d, Lbp.Describe(other, 64, 32, 4, 2)) < 0.9f);
    }
}

public class LivenessTests
{
    private static bool Run(LivenessDetector d, IEnumerable<(float ear, float yaw)> seq, double fps = 15)
    {
        int i = 0; bool live = false;
        foreach (var (ear, yaw) in seq) live = d.Feed(new LivenessFrame(i++ / fps, ear, yaw, 0.5f));
        return live;
    }

    private static IEnumerable<(float, float)> Open(int n, float yaw = 0) => Enumerable.Repeat((0.30f, yaw), n);

    [Fact]
    public void Blink_IsDetected()
    {
        var d = new LivenessDetector(LivenessMode.BlinkOnly);
        var seq = Open(15).Concat(new[] { (0.22f, 0f), (0.10f, 0f), (0.08f, 0f), (0.18f, 0f) }).Concat(Open(5));
        Assert.True(Run(d, seq));
        Assert.Equal(1, d.Blinks);
    }

    [Fact]
    public void StillPhoto_IsNotLive()
    {
        var d = new LivenessDetector(LivenessMode.BlinkOrHeadTurn);
        Assert.False(Run(d, Open(60)));
    }

    [Fact]
    public void SmallJitter_IsNotLive()
    {
        var rnd = new Random(3);
        var d = new LivenessDetector(LivenessMode.BlinkOrHeadTurn);
        var seq = Enumerable.Range(0, 60).Select(_ => (0.30f + (float)(rnd.NextDouble() - 0.5) * 0.03f, (float)(rnd.NextDouble() - 0.5) * 0.05f));
        Assert.False(Run(d, seq));
    }

    [Fact]
    public void LongClosure_IsNotABlink()
    {
        var d = new LivenessDetector(LivenessMode.BlinkOnly);
        var seq = Open(15).Concat(Enumerable.Repeat((0.08f, 0f), 30)).Concat(Open(10));
        Assert.False(Run(d, seq));
    }

    [Fact]
    public void HeadTurn_CountsOnlyWhenAllowed()
    {
        var turn = Open(10, 0).Concat(Open(5, 0.12f)).Concat(Open(5, 0.28f));
        Assert.True(Run(new LivenessDetector(LivenessMode.BlinkOrHeadTurn), turn));
        Assert.False(Run(new LivenessDetector(LivenessMode.BlinkOnly), turn));
    }

    [Fact]
    public void TurnWithRollingHead_LooksLikeAWavedPhoto()
    {
        var d = new LivenessDetector(LivenessMode.BlinkOrHeadTurn);
        int i = 0; bool live = false;
        foreach (var (yaw, roll) in new[] { (0f, 0f), (0f, 0f), (0f, 0f), (0.15f, 6f), (0.15f, 6f), (0.3f, 12f), (0.3f, 12f), (0.3f, 12f) })
            live = d.Feed(new LivenessFrame(i++ / 15.0, 0.3f, yaw, 0.5f, roll));
        Assert.False(live);
    }

    [Fact]
    public void Off_IsAlwaysLive() => Assert.True(Run(new LivenessDetector(LivenessMode.Off), Open(1)));
}

public class PresenceTests
{
    [Fact]
    public void LocksAfterAwayTime_WithWarningFirst()
    {
        var m = new PresenceMonitor(awaySeconds: 10, warnSeconds: 3, ignoreIfActiveSeconds: 5);
        Assert.Equal(PresenceAction.None, m.Update(0, PresenceState.Present, 60).Action);
        Assert.Equal(PresenceAction.None, m.Update(1, PresenceState.Away, 60).Action);
        Assert.Equal(PresenceAction.None, m.Update(5, PresenceState.Away, 60).Action);
        var warn = m.Update(9, PresenceState.Away, 60);
        Assert.Equal(PresenceAction.Warn, warn.Action);
        Assert.Equal(2, warn.SecondsLeft);
        Assert.Equal(PresenceAction.Lock, m.Update(11, PresenceState.Away, 60).Action);
        Assert.Equal(PresenceAction.Paused, m.Update(12, PresenceState.Away, 60).Action);
        m.Reset();
        Assert.Equal(PresenceAction.None, m.Update(13, PresenceState.Away, 60).Action);
    }

    [Fact]
    public void ReturningOrTyping_CancelsTheCountdown()
    {
        var m = new PresenceMonitor(10, 3, 5);
        m.Update(0, PresenceState.Away, 60);
        Assert.Equal(PresenceAction.Warn, m.Update(8, PresenceState.Away, 60).Action);
        Assert.Equal(PresenceAction.None, m.Update(9, PresenceState.Present, 60).Action);
        Assert.Equal(PresenceAction.None, m.Update(15, PresenceState.Away, 60).Action); // count restarts
        Assert.Equal(PresenceAction.None, m.Update(30, PresenceState.Away, 1).Action);  // typing
        Assert.Equal(PresenceAction.None, m.Update(31, PresenceState.Away, 60).Action); // restarted again
    }

    [Fact]
    public void CameraTrouble_NeverLocks()
    {
        var m = new PresenceMonitor(5, 2, 5);
        for (int t = 0; t < 100; t++) Assert.NotEqual(PresenceAction.Lock, m.Update(t, PresenceState.Unknown, 999).Action);
    }
}

public class MatcherTests
{
    private static float[] Unit(int dim, int seed, float[]? near = null, float noise = 0)
    {
        var r = new Random(seed);
        var v = new float[dim];
        for (int i = 0; i < dim; i++) v[i] = near == null ? (float)(r.NextDouble() * 2 - 1) : near[i] + (float)(r.NextDouble() * 2 - 1) * noise;
        return VectorMath.Normalize(v);
    }

    private static FaceTemplate Template(float[] face, float[] eye)
    {
        var t = new FaceTemplate { EmbedderId = EmbedderIds.OpenFace };
        for (int i = 0; i < 6; i++)
            t.Samples.Add(new TemplateSample { Face = Unit(128, 100 + i, face, 0.02f), LeftEye = eye, RightEye = eye });
        return t;
    }

    [Fact]
    public void SamePerson_Matches_StrangerDoesNot()
    {
        var face = Unit(128, 1); var eye = Unit(472, 2);
        var m = new Matcher(Template(face, eye), new EyeUnlockSettings());
        var same = m.Match(new FaceProbe { Face = Unit(128, 7, face, 0.02f), LeftEye = eye, RightEye = eye }, EmbedderIds.OpenFace);
        Assert.True(same.IsMatch, same.Reason);
        var stranger = m.Match(new FaceProbe { Face = Unit(128, 9), LeftEye = eye, RightEye = eye }, EmbedderIds.OpenFace);
        Assert.False(stranger.IsMatch);
        Assert.False(stranger.FacePassed);
    }

    [Fact]
    public void FaceAloneIsNotEnough_EyesMustAgree()
    {
        var face = Unit(128, 1); var eye = Unit(472, 2);
        var m = new Matcher(Template(face, eye), new EyeUnlockSettings());
        var otherEyes = Unit(472, 3);
        var r = m.Match(new FaceProbe { Face = face, LeftEye = otherEyes, RightEye = otherEyes }, EmbedderIds.OpenFace);
        Assert.True(r.FacePassed);
        Assert.False(r.IsMatch);
    }

    [Fact]
    public void DifferentModel_IsRefused()
    {
        var face = Unit(128, 1); var eye = Unit(472, 2);
        var m = new Matcher(Template(face, eye), new EyeUnlockSettings());
        Assert.False(m.Match(new FaceProbe { Face = face, LeftEye = eye, RightEye = eye }, EmbedderIds.SFace).IsMatch);
    }

    [Fact]
    public void Strictness_ScalesThreshold()
    {
        var t = Template(Unit(128, 1), Unit(472, 2));
        Assert.True(new Matcher(t, new EyeUnlockSettings { Strictness = 0.8f }).FaceThreshold < new Matcher(t, new EyeUnlockSettings()).FaceThreshold);
    }

    [Fact]
    public void Template_RoundTripsAsJson()
    {
        var t = Template(Unit(128, 1), Unit(472, 2));
        t.OpenEyeRatio = 0.31f;
        var back = FaceTemplate.FromJson(t.ToJson());
        Assert.Equal(t.Samples.Count, back.Samples.Count);
        Assert.Equal(t.Samples[3].Face, back.Samples[3].Face);
        Assert.Equal(0.31f, back.OpenEyeRatio);
    }

    [Fact]
    public void TooFewSamples_IsRejected()
    {
        var t = new FaceTemplate();
        t.Samples.Add(new TemplateSample { Face = Unit(128, 1) });
        Assert.Throws<InvalidDataException>(() => new Matcher(t, new EyeUnlockSettings()));
    }
}

public class StorageAndIpcTests
{
    [Fact]
    public void SecureStore_RoundTrips_AndDetectsTampering()
    {
        var dir = Path.Combine(Path.GetTempPath(), "eu-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SecureStore(dir, new TestOnlyProtector());
            store.WriteJson(SecureStore.CredentialFile, new SavedCredential { UserName = "varun", Domain = "PC", Password = "p@ss word ✓" });
            var raw = File.ReadAllBytes(Path.Combine(dir, SecureStore.CredentialFile));
            Assert.DoesNotContain("p@ss", System.Text.Encoding.UTF8.GetString(raw));
            Assert.Equal("p@ss word ✓", store.ReadJson<SavedCredential>(SecureStore.CredentialFile)!.Password);

            raw[^1] ^= 0xFF;
            File.WriteAllBytes(Path.Combine(dir, SecureStore.CredentialFile), raw);
            Assert.ThrowsAny<Exception>(() => store.Read(SecureStore.CredentialFile));

            store.Delete(SecureStore.CredentialFile);
            Assert.False(store.Exists(SecureStore.CredentialFile));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SecureStore_FileCannotBeSwappedUnderAnotherName()
    {
        var dir = Path.Combine(Path.GetTempPath(), "eu-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SecureStore(dir, new TestOnlyProtector());
            store.Write(SecureStore.TemplateFile, "template");
            File.Copy(Path.Combine(dir, SecureStore.TemplateFile), Path.Combine(dir, SecureStore.CredentialFile));
            Assert.ThrowsAny<Exception>(() => store.Read(SecureStore.CredentialFile));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ProviderProtocol_RoundTripsUnicode()
    {
        var line = ProviderProtocol.Ok("varun@outlook.com", "MicrosoftAccount", "pässwörd 12 ✓");
        var (cmd, args) = ProviderProtocol.Parse(line);
        Assert.Equal("OK", cmd);
        Assert.Equal("pässwörd 12 ✓", ProviderProtocol.FromB64(args[2]));
        Assert.True(ProviderProtocol.MeansPasswordIsStale(0xC000006D));
        Assert.False(ProviderProtocol.MeansPasswordIsStale(0));
    }

    [Fact]
    public async Task Framing_WorksOverANamedPipe()
    {
        string name = "eu-test-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var serverTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            var req = await Framing.ReadAsync<PipeRequest>(server);
            await Framing.WriteAsync(server, new PipeResponse { Ok = true, Message = "got " + req!.Op, Settings = req.Settings });
        });
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);
        await Framing.WriteAsync(client, new PipeRequest { Op = Ops.Status, Settings = new EyeUnlockSettings { Liveness = LivenessMode.BlinkOnly } });
        var resp = await Framing.ReadAsync<PipeResponse>(client);
        await serverTask;
        Assert.True(resp!.Ok);
        Assert.Equal("got status", resp.Message);
        Assert.Equal(LivenessMode.BlinkOnly, resp.Settings!.Liveness);
    }

    [Fact]
    public void Settings_AreClamped()
    {
        var s = new EyeUnlockSettings { SignInTimeoutSeconds = 9999, Strictness = 5, WalkAwaySeconds = 1 }.Clamp();
        Assert.Equal(60, s.SignInTimeoutSeconds);
        Assert.Equal(1.4f, s.Strictness);
        Assert.Equal(5, s.WalkAwaySeconds);
    }
}

public class AuthenticatorTests
{
    private sealed class ScriptedAnalyzer : IFaceAnalyzer
    {
        private readonly Func<int, FaceAnalysis?> _script; private int _n;
        public ScriptedAnalyzer(Func<int, FaceAnalysis?> script) => _script = script;
        public string EmbedderId => EmbedderIds.OpenFace;
        public FaceAnalysis? Analyze(OpenCvSharp.Mat bgr) => _script(_n++);
    }

    private static float[] Vec(int dim, int seed) { var r = new Random(seed); return VectorMath.Normalize(Enumerable.Range(0, dim).Select(_ => (float)r.NextDouble() - 0.5f).ToArray()); }
    private static readonly float[] FaceV = Vec(128, 1), EyeV = Vec(472, 2), ClosedEyeV = Vec(472, 3), Stranger = Vec(128, 4);

    private static FaceAnalysis A(float[] face, float[] eye, float ear) => new()
    {
        FaceCount = 1, X = 0, Y = 0, Width = 100, Height = 100, DetectorScore = 0.9f, Landmarks = new P2[68],
        FaceEmbedding = face, LeftEye = eye, RightEye = eye, EyeAspectRatio = ear, Yaw = 0, Pitch = 0.5f, Roll = 0, Sharpness = 50, Brightness = 120,
    };

    private static FaceTemplate T()
    {
        var t = new FaceTemplate { EmbedderId = EmbedderIds.OpenFace, OpenEyeRatio = 0.3f };
        for (int i = 0; i < 5; i++) t.Samples.Add(new TemplateSample { Face = FaceV, LeftEye = EyeV, RightEye = EyeV });
        return t;
    }

    private static AuthResult Run(Func<int, FaceAnalysis?> script, LivenessMode mode = LivenessMode.BlinkOnly)
    {
        var frames = new ImageSequenceFrameSource(new List<Func<OpenCvSharp.Mat>> { () => new OpenCvSharp.Mat(4, 4, OpenCvSharp.MatType.CV_8UC3) }) { Loop = true };
        var s = new EyeUnlockSettings { Liveness = mode, SignInTimeoutSeconds = 5 };
        return new Authenticator(new ScriptedAnalyzer(script), T(), s).Run(frames, null, CancellationToken.None, n => n / 15.0);
    }

    [Fact]
    public void Blink_Unlocks_EvenThoughClosedEyesDontMatchTheEyeTemplate()
    {
        // open for 10 frames, eyes shut (eye texture changes) for 3, then open again
        var r = Run(i => i is >= 10 and < 13 ? A(FaceV, ClosedEyeV, 0.08f) : A(FaceV, EyeV, 0.30f));
        Assert.Equal(AuthOutcome.Success, r.Outcome);
    }

    [Fact]
    public void NoBlink_DoesNotUnlock()
    {
        var r = Run(_ => A(FaceV, EyeV, 0.30f));
        Assert.Equal(AuthOutcome.TimedOut, r.Outcome);
    }

    [Fact]
    public void Stranger_IsReportedAsWrongFace()
    {
        var r = Run(_ => A(Stranger, EyeV, 0.30f), LivenessMode.Off);
        Assert.Equal(AuthOutcome.WrongFace, r.Outcome);
    }

    [Fact]
    public void NoFace_TimesOut()
    {
        var r = Run(_ => null, LivenessMode.Off);
        Assert.Equal(AuthOutcome.TimedOut, r.Outcome);
    }
}
