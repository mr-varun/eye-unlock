namespace EyeUnlock.Core.Presence;

public enum PresenceState { Present, Away, Unknown }

public enum PresenceAction { None, Warn, Lock, Paused }

public readonly record struct PresenceDecision(PresenceAction Action, int SecondsLeft, string Reason);

/// <summary>
/// Decides when to lock after you walk away. "Away" means no face that matches you. Unknown (camera busy, too dark)
/// never locks. Recent keyboard or mouse use also holds the lock off, so a bad camera frame can't lock you out mid-task.
/// </summary>
public sealed class PresenceMonitor
{
    private readonly int _awaySeconds, _warnSeconds, _ignoreIfActiveSeconds;
    private double? _awaySince;
    private bool _locked;

    public PresenceMonitor(int awaySeconds, int warnSeconds, int ignoreIfActiveSeconds)
    {
        _awaySeconds = awaySeconds; _warnSeconds = Math.Min(warnSeconds, awaySeconds); _ignoreIfActiveSeconds = ignoreIfActiveSeconds;
    }

    public PresenceMonitor(EyeUnlockSettings s) : this(s.WalkAwaySeconds, s.WalkAwayWarningSeconds, s.WalkAwayIgnoreIfActiveSeconds) { }

    /// <summary>Call once per check. secondsSinceInput is the time since the last keyboard or mouse input.</summary>
    public PresenceDecision Update(double now, PresenceState state, double secondsSinceInput)
    {
        if (_locked) return new(PresenceAction.Paused, 0, "Locked");
        if (secondsSinceInput < _ignoreIfActiveSeconds)
        {
            _awaySince = null;
            return new(PresenceAction.None, 0, "You're using the PC");
        }
        switch (state)
        {
            case PresenceState.Present:
                _awaySince = null;
                return new(PresenceAction.None, 0, "You're here");
            case PresenceState.Unknown:
                _awaySince = null;
                return new(PresenceAction.Paused, 0, "Camera unavailable");
        }
        _awaySince ??= now;
        double away = now - _awaySince.Value;
        int left = (int)Math.Ceiling(_awaySeconds - away);
        if (left <= 0) { _locked = true; return new(PresenceAction.Lock, 0, "You walked away"); }
        if (left <= _warnSeconds) return new(PresenceAction.Warn, left, "Locking soon");
        return new(PresenceAction.None, left, "No one in view");
    }

    /// <summary>Call after the session is unlocked again.</summary>
    public void Reset() { _locked = false; _awaySince = null; }
}
