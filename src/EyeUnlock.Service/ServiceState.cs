using System.Text.Json;
using EyeUnlock.Core;
using EyeUnlock.Core.Ipc;
using EyeUnlock.Core.Matching;
using EyeUnlock.Core.Storage;

namespace EyeUnlock.Service;

/// <summary>What the service knows: template, saved credential, settings and the failed-attempt counter.</summary>
public sealed class ServiceState
{
    private readonly SecureStore _store;
    private readonly object _gate = new();
    private FaceTemplate? _template;
    private SavedCredential? _credential;
    private EyeUnlockSettings _settings;
    private readonly List<DateTime> _failures = new();
    private DateTime? _lockedOutUntil;

    public ServiceState(SecureStore store)
    {
        _store = store;
        _settings = LoadSettings();
        try { var t = _store.Read(SecureStore.TemplateFile); if (t != null) _template = FaceTemplate.FromJson(t); }
        catch (Exception ex) { Log.Error("Could not read the face template", ex); }
        try { _credential = _store.ReadJson<SavedCredential>(SecureStore.CredentialFile); }
        catch (Exception ex) { Log.Error("Could not read the saved credential", ex); }
    }

    public EyeUnlockSettings Settings { get { lock (_gate) return Clone(_settings); } }
    public FaceTemplate? Template { get { lock (_gate) return _template; } }

    public SavedCredential? Credential { get { lock (_gate) return _credential; } }

    public void SaveTemplate(FaceTemplate t)
    {
        t.Validate();
        lock (_gate)
        {
            _store.Write(SecureStore.TemplateFile, t.ToJson());
            _template = t;
            _failures.Clear(); _lockedOutUntil = null;
        }
        Log.Info($"Template saved: {t.Samples.Count} samples, model {t.EmbedderId}");
    }

    public void SaveCredential(SavedCredential c)
    {
        lock (_gate)
        {
            _store.WriteJson(SecureStore.CredentialFile, c);
            _credential = c;
        }
        Security.SetEnrolledSid(c.Sid);
        Log.Info($"Credential saved for {c.Domain}\\{c.UserName}");
    }

    public void MarkCredentialStale(uint status)
    {
        lock (_gate)
        {
            if (_credential == null) return;
            _credential.NeedsUpdate = true;
            _store.WriteJson(SecureStore.CredentialFile, _credential);
        }
        Log.Warn($"Windows refused the saved password (0x{status:X8}); eye unlock is paused until it's updated in Setup.");
    }

    public void SaveSettings(EyeUnlockSettings s)
    {
        s.Clamp();
        lock (_gate)
        {
            _settings = Clone(s);
            File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    public void ClearAll()
    {
        lock (_gate)
        {
            _store.Delete(SecureStore.TemplateFile);
            _store.Delete(SecureStore.CredentialFile);
            _template = null; _credential = null;
            _failures.Clear(); _lockedOutUntil = null;
        }
        Security.SetEnrolledSid(null);
        Log.Info("Template and credential removed.");
    }

    public void RecordFailure()
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            _failures.Add(now);
            _failures.RemoveAll(f => now - f > TimeSpan.FromMinutes(30));
            if (_failures.Count >= _settings.MaxFailedAttempts)
            {
                _lockedOutUntil = now.AddMinutes(_settings.LockoutMinutes);
                _failures.Clear();
                Log.Warn($"Too many unrecognised faces; eye unlock paused until {_lockedOutUntil:u}");
            }
        }
    }

    public void RecordSuccess() { lock (_gate) _failures.Clear(); }

    public void ResetLockout() { lock (_gate) { _lockedOutUntil = null; _failures.Clear(); } }

    public bool IsLockedOut(out DateTime until)
    {
        lock (_gate)
        {
            until = _lockedOutUntil ?? default;
            if (_lockedOutUntil is { } u && u > DateTime.UtcNow) return true;
            _lockedOutUntil = null;
            return false;
        }
    }

    public ServiceStatus Status()
    {
        lock (_gate)
        {
            bool locked = _lockedOutUntil is { } u && u > DateTime.UtcNow;
            return new ServiceStatus
            {
                Enrolled = _template != null,
                CredentialSaved = _credential != null,
                CredentialNeedsUpdate = _credential?.NeedsUpdate ?? false,
                UserName = _credential?.UserName,
                Domain = _credential?.Domain,
                EnrolledSid = _credential?.Sid,
                EmbedderId = _template?.EmbedderId,
                EnrolledUtc = _template?.CreatedUtc,
                LockedOut = locked,
                LockedOutUntilUtc = locked ? _lockedOutUntil : null,
                ServiceVersion = typeof(ServiceState).Assembly.GetName().Version?.ToString() ?? "",
            };
        }
    }

    private static EyeUnlockSettings LoadSettings()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return (JsonSerializer.Deserialize<EyeUnlockSettings>(File.ReadAllText(AppPaths.SettingsFile)) ?? new()).Clamp();
        }
        catch (Exception ex) { Log.Error("Settings file unreadable, using defaults", ex); }
        return new EyeUnlockSettings();
    }

    private static EyeUnlockSettings Clone(EyeUnlockSettings s) =>
        JsonSerializer.Deserialize<EyeUnlockSettings>(JsonSerializer.Serialize(s))!;
}
