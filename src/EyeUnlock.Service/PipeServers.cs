using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using EyeUnlock.Core;
using EyeUnlock.Core.Auth;
using EyeUnlock.Core.Ipc;
using EyeUnlock.Core.Matching;
using EyeUnlock.Core.Storage;
using Microsoft.Extensions.Hosting;

namespace EyeUnlock.Service;

public abstract class PipeServerBase : BackgroundService
{
    protected abstract string Name { get; }
    protected abstract PipeSecurity CreateSecurity();
    protected abstract Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 64 * 1024, 64 * 1024, CreateSecurity());
                await pipe.WaitForConnectionAsync(stoppingToken);
                var connected = pipe; pipe = null;
                _ = Task.Run(async () =>
                {
                    try { await HandleAsync(connected, stoppingToken); }
                    catch (Exception ex) when (ex is OperationCanceledException or IOException and not (FileNotFoundException or FileLoadException)) { }
                    catch (Exception ex) { Log.Error($"{Name} request failed", ex); }
                    finally { connected.Dispose(); }
                }, stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log.Error($"{Name} pipe error", ex);
                await Task.Delay(1000, stoppingToken).ContinueWith(_ => { });
            }
            finally { pipe?.Dispose(); }
        }
    }

    protected static PipeSecurity Allow(params (SecurityIdentifier sid, PipeAccessRights rights)[] rules)
    {
        var s = new PipeSecurity();
        foreach (var (sid, rights) in rules) s.AddAccessRule(new PipeAccessRule(sid, rights, AccessControlType.Allow));
        return s;
    }
}

/// <summary>The sign-in tile's pipe. SYSTEM only, and the caller must be Windows' LogonUI.exe.</summary>
public sealed class ProviderPipeServer : PipeServerBase
{
    private readonly ServiceState _state;
    private readonly CameraAuthService _auth;
    public ProviderPipeServer(ServiceState state, CameraAuthService auth) { _state = state; _auth = auth; }

    protected override string Name => PipeNames.Provider;
    // CreateNewInstance: without it the service can't listen for the next connection while one is open, so a
    // refused password (RESULT) could go unheard.
    protected override PipeSecurity CreateSecurity() => Allow((Security.System, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance | PipeAccessRights.Synchronize));

    private static bool CallerIsLogonUi(NamedPipeServerStream pipe)
    {
        var path = Security.ClientProcessPath(pipe.SafePipeHandle);
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "LogonUI.exe");
        bool ok = path != null && string.Equals(Path.GetFullPath(path), expected, StringComparison.OrdinalIgnoreCase);
        if (!ok) Log.Warn($"Provider pipe: refused caller {path ?? "(unknown)"}");
        return ok;
    }

    private static Task Send(Stream s, string line, CancellationToken ct) =>
        s.WriteAsync(Encoding.ASCII.GetBytes(line), ct).AsTask().ContinueWith(_ => s.FlushAsync(ct), ct).Unwrap();

    protected override async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        if (!CallerIsLogonUi(pipe)) return;
        var line = await ProviderProtocol.ReadLineAsync(pipe, ct);
        if (line == null) return;
        var (cmd, args) = ProviderProtocol.Parse(line);

        switch (cmd)
        {
            case "PING":
                await Send(pipe, "PONG\n", ct);
                return;

            case "RESULT":
                if (args.Length == 1 && uint.TryParse(args[0], System.Globalization.NumberStyles.HexNumber, null, out var status))
                {
                    Log.Warn($"Sign-in tile reports Windows refused the sign-in: 0x{status:X8}");
                    if (ProviderProtocol.MeansPasswordIsStale(status)) _state.MarkCredentialStale(status);
                }
                return;

            case "AUTH":
                await AuthenticateAsync(pipe, ct);
                return;
        }
    }

    private async Task AuthenticateAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        var cred = _state.Credential;
        if (_state.IsLockedOut(out var until))
        {
            await Send(pipe, ProviderProtocol.Fail($"Eye unlock is paused after several unrecognised faces. Use your password or PIN (until {until.ToLocalTime():t})."), ct);
            return;
        }
        if (_state.Template == null || cred == null)
        {
            await Send(pipe, ProviderProtocol.Fail("Eye unlock isn't fully set up. Use your password or PIN."), ct);
            return;
        }
        if (cred.NeedsUpdate)
        {
            await Send(pipe, ProviderProtocol.Fail("Your Windows password changed. Sign in with it, then update it in Eye Unlock Setup."), ct);
            return;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // One writer keeps lines in order. When the tile goes away it closes the pipe; the next failed write
        // (a status line or the once-a-second keep-alive the tile ignores) cancels the camera check.
        var lines = System.Threading.Channels.Channel.CreateUnbounded<string>();
        var writer = Task.Run(async () =>
        {
            try
            {
                await foreach (var l in lines.Reader.ReadAllAsync(ct)) await Send(pipe, l, ct);
            }
            catch { cts.Cancel(); }
        });
        using var keepAlive = new Timer(_ => lines.Writer.TryWrite("NOOP\n"), null, 1000, 1000);

        var result = await _auth.AuthenticateAsync(text => lines.Writer.TryWrite(ProviderProtocol.Status(text)), cts.Token);
        keepAlive.Change(Timeout.Infinite, Timeout.Infinite);
        if (result.Outcome == AuthOutcome.Success)
        {
            _state.RecordSuccess();
            var c = _state.Credential;
            if (c == null || c.NeedsUpdate) lines.Writer.TryWrite(ProviderProtocol.Fail("No saved password. Use your password or PIN."));
            else
            {
                lines.Writer.TryWrite(ProviderProtocol.Ok(c.UserName, c.Domain, c.Password));
                Log.Info("Face recognised; credential handed to the sign-in screen.");
            }
        }
        else
        {
            if (result.Outcome == AuthOutcome.WrongFace) _state.RecordFailure();
            if (result.Outcome != AuthOutcome.Cancelled) lines.Writer.TryWrite(ProviderProtocol.Fail(result.Message));
        }
        lines.Writer.TryComplete();
        await writer;
    }
}

/// <summary>Setup app's pipe. Administrators only.</summary>
public sealed class AdminPipeServer : PipeServerBase
{
    private readonly ServiceState _state;
    private readonly CameraAuthService _auth;
    public AdminPipeServer(ServiceState state, CameraAuthService auth) { _state = state; _auth = auth; }

    protected override string Name => PipeNames.Admin;
    protected override PipeSecurity CreateSecurity() => Allow(
        (Security.System, PipeAccessRights.FullControl),
        (Security.Admins, PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize));

    protected override async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var req = await Framing.ReadAsync<PipeRequest>(pipe, ct);
            if (req == null) return;
            PipeResponse resp;
            try { resp = Handle(req); }
            catch (Exception ex) { Log.Error("Admin request " + req.Op, ex); resp = PipeResponse.Fail(ex.Message); }
            finally { req.Password = null; }
            await Framing.WriteAsync(pipe, resp, ct);
        }
    }

    private PipeResponse Handle(PipeRequest req)
    {
        switch (req.Op)
        {
            case Ops.Status:
                return new PipeResponse { Ok = true, Status = _state.Status() };

            case Ops.SaveTemplate:
            {
                var t = FaceTemplate.FromJson(req.TemplateJson ?? throw new ArgumentException("No template"));
                t.Validate();
                if (t.EmbedderId != _auth.EmbedderId)
                    return PipeResponse.Fail($"The setup app used face model {t.EmbedderId} but the service uses {_auth.EmbedderId}. Restart the service and enrol again.");
                _state.SaveTemplate(t);
                return PipeResponse.Success("Face saved.");
            }

            case Ops.SetCredential:
            {
                if (string.IsNullOrWhiteSpace(req.UserName) || string.IsNullOrEmpty(req.Password))
                    return PipeResponse.Fail("User name and password are needed.");
                string domain = string.IsNullOrWhiteSpace(req.Domain) ? Environment.MachineName : req.Domain.Trim();
                string sid;
                try { sid = Security.VerifyPassword(req.UserName.Trim(), domain, req.Password); }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    return PipeResponse.Fail("Windows didn't accept that user name and password: " + ex.Message);
                }
                _state.SaveCredential(new SavedCredential { UserName = req.UserName.Trim(), Domain = domain, Password = req.Password, Sid = sid });
                return PipeResponse.Success("Password checked and saved.");
            }

            case Ops.GetSettings:
                return new PipeResponse { Ok = true, Settings = _state.Settings };

            case Ops.SetSettings:
                _state.SaveSettings(req.Settings ?? throw new ArgumentException("No settings"));
                return new PipeResponse { Ok = true, Settings = _state.Settings };

            case Ops.TestMatch:
            {
                var m = _auth.Match(req.Probe ?? throw new ArgumentException("No probe"), req.EmbedderId ?? "");
                return new PipeResponse { Ok = true, IsMatch = m.IsMatch, FaceDistance = m.FaceDistance, FaceThreshold = m.FaceThreshold, EyeSimilarity = m.EyeSimilarity, Message = m.Reason };
            }

            case Ops.ResetLockout:
                _state.ResetLockout();
                return PipeResponse.Success();

            case Ops.ClearAll:
                _state.ClearAll();
                return PipeResponse.Success("Eye unlock data removed.");

            default:
                return PipeResponse.Fail("Unknown request");
        }
    }
}

/// <summary>Tray app's pipe. Any signed-in user may connect, but only the enrolled user gets answers.</summary>
public sealed class UserPipeServer : PipeServerBase
{
    private readonly ServiceState _state;
    private readonly CameraAuthService _auth;
    public UserPipeServer(ServiceState state, CameraAuthService auth) { _state = state; _auth = auth; }

    protected override string Name => PipeNames.User;
    protected override PipeSecurity CreateSecurity() => Allow(
        (Security.System, PipeAccessRights.FullControl),
        (Security.AuthUsers, PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize));

    protected override async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        string? callerSid = null;
        // Use WindowsIdentity once as ourselves first. Its assemblies can't be loaded while impersonating the client
        // (identification level only), and .NET remembers the failed load for the life of the process.
        using (var self = WindowsIdentity.GetCurrent()) _ = self.User?.Value;
        pipe.RunAsClient(() => callerSid = WindowsIdentity.GetCurrent().User?.Value);
        var lastRequest = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            var req = await Framing.ReadAsync<PipeRequest>(pipe, ct);
            if (req == null) return;
            // at most a few requests a second per connection
            var wait = TimeSpan.FromMilliseconds(250) - (DateTime.UtcNow - lastRequest);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            lastRequest = DateTime.UtcNow;

            var status = _state.Status();
            bool isEnrolledUser = callerSid != null && status.EnrolledSid != null &&
                                  string.Equals(callerSid, status.EnrolledSid, StringComparison.OrdinalIgnoreCase);
            PipeResponse resp;
            if (req.Op == Ops.Status)
                resp = new PipeResponse { Ok = true, Status = new ServiceStatus { Enrolled = status.Enrolled && isEnrolledUser, LockedOut = status.LockedOut, ServiceVersion = status.ServiceVersion } };
            else if (!isEnrolledUser)
                resp = PipeResponse.Fail("This account isn't the one set up for eye unlock.");
            else if (req.Op == Ops.GetSettings)
                resp = new PipeResponse { Ok = true, Settings = _state.Settings };
            else if (req.Op == Ops.VerifyPresence && req.Probe != null && status.Enrolled)
            {
                var m = _auth.Match(req.Probe, req.EmbedderId ?? "");
                resp = new PipeResponse { Ok = true, IsMatch = m.IsMatch };
            }
            else resp = PipeResponse.Fail("Not available");
            await Framing.WriteAsync(pipe, resp, ct);
        }
    }
}
