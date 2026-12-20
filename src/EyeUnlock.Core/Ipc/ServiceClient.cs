using System.IO.Pipes;

namespace EyeUnlock.Core.Ipc;

/// <summary>Client for the service's admin and user pipes. Reconnects on demand; one request at a time.</summary>
public sealed class ServiceClient : IDisposable
{
    private readonly string _pipeName;
    private NamedPipeClientStream? _pipe;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ServiceClient(string pipeName) => _pipeName = pipeName;

    public static ServiceClient Admin() => new(PipeNames.Admin);
    public static ServiceClient User() => new(PipeNames.User);

    public async Task<PipeResponse> SendAsync(PipeRequest request, int timeoutMs = 15000)
    {
        await _gate.WaitAsync();
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (_pipe == null || !_pipe.IsConnected)
                    {
                        _pipe?.Dispose();
                        _pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
                            System.Security.Principal.TokenImpersonationLevel.Identification);
                        await _pipe.ConnectAsync(3000, cts.Token);
                    }
                    await Framing.WriteAsync(_pipe, request, cts.Token);
                    return await Framing.ReadAsync<PipeResponse>(_pipe, cts.Token) ?? PipeResponse.Fail("The service closed the connection.");
                }
                catch (TimeoutException)
                {
                    return PipeResponse.Fail("The Eye Unlock service isn't running. Start it with scripts\\install.ps1, or from Services.");
                }
                catch (UnauthorizedAccessException)
                {
                    return PipeResponse.Fail("Access denied. Run this app as administrator.");
                }
                catch (IOException) when (attempt == 0)
                {
                    _pipe?.Dispose(); _pipe = null; // stale connection: try once more
                }
            }
            return PipeResponse.Fail("Couldn't talk to the Eye Unlock service.");
        }
        catch (OperationCanceledException) { return PipeResponse.Fail("The Eye Unlock service didn't answer in time."); }
        catch (Exception ex) { return PipeResponse.Fail(ex.Message); }
        finally
        {
            request.Password = null;
            _gate.Release();
        }
    }

    public void Dispose() { _pipe?.Dispose(); _gate.Dispose(); }
}
