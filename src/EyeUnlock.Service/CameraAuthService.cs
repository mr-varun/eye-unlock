using EyeUnlock.Core;
using EyeUnlock.Core.Auth;
using EyeUnlock.Core.Matching;
using EyeUnlock.Core.Vision;

namespace EyeUnlock.Service;

/// <summary>Owns the face engine and runs one camera check at a time.</summary>
public sealed class CameraAuthService : IDisposable
{
    private readonly ServiceState _state;
    private readonly Lazy<FaceEngine> _engine;
    private readonly SemaphoreSlim _cameraGate = new(1, 1);
    private readonly object _engineGate = new();
    private CancellationTokenSource? _current;

    public CameraAuthService(ServiceState state)
    {
        _state = state;
        _engine = new Lazy<FaceEngine>(() =>
        {
            var models = ModelFiles.Locate();
            Log.Info("Loading face models from " + Path.GetDirectoryName(models.Detector));
            var e = new FaceEngine(models);
            Log.Info("Face models loaded: " + e.EmbedderId);
            return e;
        }, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Loads the models in the background at start-up, so the first sign-in isn't slow.</summary>
    public void Warm() => Task.Run(() => { try { _ = _engine.Value; } catch (Exception ex) { Log.Error("Face models failed to load", ex); } });

    public string EmbedderId => _engine.Value.EmbedderId;

    public MatchResult Match(FaceProbe probe, string embedderId)
    {
        var t = _state.Template ?? throw new InvalidOperationException("Not enrolled");
        return new Matcher(t, _state.Settings).Match(probe, embedderId);
    }

    public async Task<AuthResult> AuthenticateAsync(Action<string> status, CancellationToken ct)
    {
        var template = _state.Template;
        if (template == null) return new AuthResult(AuthOutcome.NotEnrolled, "Eye unlock isn't set up yet. Use your password or PIN.");

        // A new request replaces an older one (for example when the sign-in screen was reopened).
        var mine = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Interlocked.Exchange(ref _current, mine)?.Cancel();
        try
        {
            await _cameraGate.WaitAsync(mine.Token);
        }
        catch (OperationCanceledException) { return new AuthResult(AuthOutcome.Cancelled, "Cancelled"); }

        try
        {
            return await Task.Run(() =>
            {
                var settings = _state.Settings;
                status("Starting the camera...");
                FaceEngine engine;
                try { engine = _engine.Value; }
                catch (Exception ex) { Log.Error("Models", ex); return new AuthResult(AuthOutcome.CameraError, "Eye unlock couldn't load its face models."); }

                IFrameSource camera;
                try { camera = CameraFrameSource.Open(settings.CameraIndex); }
                catch (Exception ex)
                {
                    Log.Error("Camera", ex);
                    return new AuthResult(AuthOutcome.CameraError, "The camera isn't available. Use your password or PIN.");
                }
                using (camera)
                lock (_engineGate)
                {
                    var r = new Authenticator(engine, template, settings).Run(camera, status, mine.Token);
                    Log.Info($"Sign-in check: {r.Outcome} after {r.Frames} frames" +
                             (r.LastMatch is { } m ? $" (face {m.FaceDistance:F3}/{m.FaceThreshold:F3}, eyes {m.EyeSimilarity:F3}/{m.EyeThreshold:F3})" : ""));
                    return r;
                }
            }, mine.Token);
        }
        catch (OperationCanceledException) { return new AuthResult(AuthOutcome.Cancelled, "Cancelled"); }
        finally
        {
            _cameraGate.Release();
            Interlocked.CompareExchange(ref _current, null, mine);
            mine.Dispose();
        }
    }

    public void Dispose()
    {
        if (_engine.IsValueCreated) _engine.Value.Dispose();
    }
}
