using System.Diagnostics;
using EyeUnlock.Core.Liveness;
using EyeUnlock.Core.Matching;
using EyeUnlock.Core.Vision;

namespace EyeUnlock.Core.Auth;

public enum AuthOutcome { Success, TimedOut, WrongFace, Cancelled, CameraError, NotEnrolled }

public sealed record AuthResult(AuthOutcome Outcome, string Message, MatchResult? LastMatch = null, int Frames = 0);

/// <summary>
/// One sign-in attempt: reads camera frames until the enrolled face has matched for enough frames
/// and the liveness check has passed, or the time runs out.
/// </summary>
public sealed class Authenticator
{
    private readonly IFaceAnalyzer _engine;
    private readonly FaceTemplate _template;
    private readonly EyeUnlockSettings _settings;
    private readonly Func<double> _clock;

    public Authenticator(IFaceAnalyzer engine, FaceTemplate template, EyeUnlockSettings settings, Func<double>? clock = null)
    {
        _engine = engine; _template = template; _settings = settings;
        var sw = Stopwatch.StartNew();
        _clock = clock ?? (() => sw.Elapsed.TotalSeconds);
    }

    /// <summary>
    /// Runs the attempt. status receives short messages for the sign-in tile. Frames can be fed by any source;
    /// timeSource lets tests drive time from the frames instead of the wall clock.
    /// </summary>
    public AuthResult Run(IFrameSource source, Action<string>? status, CancellationToken ct, Func<int, double>? frameTime = null)
    {
        var matcher = new Matcher(_template, _settings);
        var liveness = new LivenessDetector(_settings.Liveness, _template.OpenEyeRatio);
        double start = _clock();
        int frames = 0, consecutive = 0, strangerFrames = 0, matchedFrames = 0, nullFrames = 0;
        MatchResult? last = null;
        string lastStatus = "";
        void Say(string s) { if (s != lastStatus) { lastStatus = s; status?.Invoke(s); } }
        Say("Looking for you...");

        while (true)
        {
            if (ct.IsCancellationRequested) return new(AuthOutcome.Cancelled, "Cancelled", last, frames);
            double now = frameTime?.Invoke(frames) ?? _clock();
            if (now - start > _settings.SignInTimeoutSeconds)
            {
                if (strangerFrames >= 5 && matchedFrames == 0)
                    return new(AuthOutcome.WrongFace, "Face not recognised. Use your password or PIN.", last, frames);
                return new(AuthOutcome.TimedOut, matchedFrames > 0 && !liveness.IsLive
                    ? "Couldn't confirm a live face. Try again, or use your password."
                    : "Couldn't recognise you in time. Try again, or use your password.", last, frames);
            }

            using var frame = source.Read();
            if (frame == null)
            {
                if (++nullFrames > 30) return new(AuthOutcome.CameraError, "The camera stopped sending pictures.", last, frames);
                if (frameTime != null && nullFrames > 0) return new(AuthOutcome.TimedOut, "No more frames", last, frames);
                Thread.Sleep(30);
                continue;
            }
            nullFrames = 0;
            frames++;

            var a = _engine.Analyze(frame);
            source.Report(a != null);
            if (a == null) { consecutive = 0; Say("Look at the camera"); continue; }
            if (a.Brightness < 35) { consecutive = 0; Say("It's too dark to see you"); continue; }

            last = matcher.Match(a.ToProbe(), _engine.EmbedderId);
            // Feed the liveness check whenever the face itself matches: during a blink the eye regions look
            // different, so the full match (face and eyes) is expected to drop for a frame or two.
            if (last.FacePassed) liveness.Feed(new LivenessFrame(now, a.EyeAspectRatio, a.Yaw, a.Pitch, a.Roll));
            if (!last.IsMatch)
            {
                consecutive = 0;
                if (last.FaceDistance > last.FaceThreshold * 1.6f) strangerFrames++;
                if (!last.FacePassed) Say("Hold still and look at the camera");
                continue;
            }

            consecutive++;
            matchedFrames++;
            if (consecutive >= _settings.RequiredMatchingFrames && liveness.IsLive)
                return new(AuthOutcome.Success, "Welcome back", last, frames);
            Say(liveness.IsLive ? "Almost there..." : liveness.Hint);
        }
    }
}
