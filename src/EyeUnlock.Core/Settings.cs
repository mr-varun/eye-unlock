namespace EyeUnlock.Core;

public enum LivenessMode
{
    /// <summary>Requires a blink. Default: the strongest check against a photo.</summary>
    BlinkOnly = 0,
    /// <summary>Requires a blink, or a clear head turn. A bit more forgiving, a bit weaker.</summary>
    BlinkOrHeadTurn = 1,
    /// <summary>No liveness check. A photo of you could unlock the PC. Not recommended.</summary>
    Off = 2,
}

/// <summary>User-adjustable settings. Stored by the service; not secret.</summary>
public sealed class EyeUnlockSettings
{
    /// <summary>CameraIndex value that means: use any connected camera that sees a face.</summary>
    public const int AnyCamera = -1;
    public int CameraIndex { get; set; } = AnyCamera;
    /// <summary>How long the sign-in tile looks for you before giving up, in seconds.</summary>
    public int SignInTimeoutSeconds { get; set; } = 15;
    public LivenessMode Liveness { get; set; } = LivenessMode.BlinkOnly;
    /// <summary>Multiplies the face distance limit: below 1 is stricter, above 1 is looser.</summary>
    public float Strictness { get; set; } = 1.0f;
    /// <summary>Minimum eye-region similarity (0-1).</summary>
    public float EyeThreshold { get; set; } = 0.72f;
    /// <summary>Matching frames needed in one attempt.</summary>
    public int RequiredMatchingFrames { get; set; } = 3;
    /// <summary>Failed attempts (a different face seen) before eye unlock pauses itself.</summary>
    public int MaxFailedAttempts { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;

    public bool WalkAwayLockEnabled { get; set; } = true;
    public int WalkAwaySeconds { get; set; } = 20;
    public int WalkAwayWarningSeconds { get; set; } = 5;
    public int WalkAwayCheckIntervalMs { get; set; } = 1000;
    /// <summary>Don't lock while the keyboard or mouse was used in the last N seconds.</summary>
    public int WalkAwayIgnoreIfActiveSeconds { get; set; } = 10;

    public EyeUnlockSettings Clamp()
    {
        CameraIndex = Math.Clamp(CameraIndex, AnyCamera, 9);
        SignInTimeoutSeconds = Math.Clamp(SignInTimeoutSeconds, 5, 60);
        Strictness = Math.Clamp(Strictness, 0.6f, 1.4f);
        EyeThreshold = Math.Clamp(EyeThreshold, 0f, 0.95f);
        RequiredMatchingFrames = Math.Clamp(RequiredMatchingFrames, 1, 10);
        MaxFailedAttempts = Math.Clamp(MaxFailedAttempts, 1, 20);
        LockoutMinutes = Math.Clamp(LockoutMinutes, 1, 240);
        WalkAwaySeconds = Math.Clamp(WalkAwaySeconds, 5, 600);
        WalkAwayWarningSeconds = Math.Clamp(WalkAwayWarningSeconds, 0, 30);
        WalkAwayCheckIntervalMs = Math.Clamp(WalkAwayCheckIntervalMs, 300, 5000);
        WalkAwayIgnoreIfActiveSeconds = Math.Clamp(WalkAwayIgnoreIfActiveSeconds, 0, 120);
        return this;
    }
}
