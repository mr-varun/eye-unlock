using System.Text.Json;
using System.Text.Json.Serialization;
using EyeUnlock.Core.Vision;

namespace EyeUnlock.Core.Ipc;

public static class PipeNames
{
    /// <summary>Sign-in tile to service. Only SYSTEM can connect (LogonUI runs as SYSTEM).</summary>
    public const string Provider = "EyeUnlock.Provider";
    /// <summary>Setup app to service. Administrators only.</summary>
    public const string Admin = "EyeUnlock.Admin";
    /// <summary>Tray app to service. Signed-in users; the service checks the caller is the enrolled user.</summary>
    public const string User = "EyeUnlock.User";
}

public static class Ops
{
    public const string Status = "status";
    public const string SaveTemplate = "saveTemplate";
    public const string SetCredential = "setCredential";
    public const string ClearAll = "clearAll";
    public const string GetSettings = "getSettings";
    public const string SetSettings = "setSettings";
    public const string TestMatch = "testMatch";
    public const string ResetLockout = "resetLockout";
    public const string VerifyPresence = "verifyPresence";
}

public sealed class PipeRequest
{
    public string Op { get; set; } = "";
    public string? TemplateJson { get; set; }
    public string? UserName { get; set; }
    public string? Domain { get; set; }
    public string? Password { get; set; }
    public FaceProbe? Probe { get; set; }
    public string? EmbedderId { get; set; }
    public EyeUnlockSettings? Settings { get; set; }
}

public sealed class ServiceStatus
{
    public bool Enrolled { get; set; }
    public bool CredentialSaved { get; set; }
    public bool CredentialNeedsUpdate { get; set; }
    public string? UserName { get; set; }
    public string? Domain { get; set; }
    public string? EnrolledSid { get; set; }
    public string? EmbedderId { get; set; }
    public DateTime? EnrolledUtc { get; set; }
    public bool LockedOut { get; set; }
    public DateTime? LockedOutUntilUtc { get; set; }
    public string ServiceVersion { get; set; } = "";
}

public sealed class PipeResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public ServiceStatus? Status { get; set; }
    public EyeUnlockSettings? Settings { get; set; }
    public bool? IsMatch { get; set; }
    public float? FaceDistance { get; set; }
    public float? FaceThreshold { get; set; }
    public float? EyeSimilarity { get; set; }

    public static PipeResponse Fail(string error) => new() { Ok = false, Error = error };
    public static PipeResponse Success(string? message = null) => new() { Ok = true, Message = message };
}

/// <summary>Length-prefixed JSON frames (4-byte little-endian length, then UTF-8). Max 4 MB.</summary>
public static class Framing
{
    public const int MaxFrame = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static async Task WriteAsync<T>(Stream s, T value, CancellationToken ct = default)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(value, Options);
        if (body.Length > MaxFrame) throw new InvalidDataException("Message too large");
        var header = BitConverter.GetBytes(body.Length);
        if (!BitConverter.IsLittleEndian) Array.Reverse(header);
        await s.WriteAsync(header, ct);
        await s.WriteAsync(body, ct);
        await s.FlushAsync(ct);
    }

    public static async Task<T?> ReadAsync<T>(Stream s, CancellationToken ct = default)
    {
        var header = new byte[4];
        if (!await ReadExactly(s, header, ct)) return default;
        if (!BitConverter.IsLittleEndian) Array.Reverse(header);
        int len = BitConverter.ToInt32(header, 0);
        if (len < 0 || len > MaxFrame) throw new InvalidDataException("Bad frame length");
        var body = new byte[len];
        if (!await ReadExactly(s, body, ct)) throw new EndOfStreamException();
        return JsonSerializer.Deserialize<T>(body, Options);
    }

    private static async Task<bool> ReadExactly(Stream s, byte[] buf, CancellationToken ct)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(read), ct);
            if (n == 0) { if (read == 0) return false; throw new EndOfStreamException(); }
            read += n;
        }
        return true;
    }
}
