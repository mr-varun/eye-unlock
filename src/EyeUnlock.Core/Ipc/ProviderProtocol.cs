using System.Text;

namespace EyeUnlock.Core.Ipc;

/// <summary>
/// The small line protocol spoken with the native sign-in tile, kept simple so the C++ side stays tiny.
/// Every line is ASCII and ends with "\n". Text fields are Base64 of UTF-8.
///   tile -> service:  "AUTH"                      start a face check
///                     "RESULT &lt;hex NTSTATUS&gt;"      how Windows answered the last sign-in we produced
///                     "PING"
///   service -> tile:  "STATUS &lt;b64 text&gt;"          progress, sent while checking
///                     "OK &lt;b64 user&gt; &lt;b64 domain&gt; &lt;b64 password&gt;"
///                     "FAIL &lt;b64 text&gt;"
///                     "PONG"
/// </summary>
public static class ProviderProtocol
{
    public static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
    public static string FromB64(string s) => Encoding.UTF8.GetString(Convert.FromBase64String(s));

    public static string Status(string text) => "STATUS " + B64(text) + "\n";
    public static string Fail(string text) => "FAIL " + B64(text) + "\n";
    public static string Ok(string user, string domain, string password) => $"OK {B64(user)} {B64(domain)} {B64(password)}\n";

    public static (string Command, string[] Args) Parse(string line)
    {
        var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return ("", Array.Empty<string>());
        return (parts[0].ToUpperInvariant(), parts.Skip(1).ToArray());
    }

    // NTSTATUS values that mean the saved password is wrong or can't be used any more.
    public const uint StatusLogonFailure = 0xC000006D;
    public const uint StatusWrongPassword = 0xC000006A;
    public const uint StatusPasswordExpired = 0xC0000071;
    public const uint StatusPasswordMustChange = 0xC0000224;
    public const uint StatusAccountLockedOut = 0xC0000234;

    public static bool MeansPasswordIsStale(uint status) =>
        status is StatusLogonFailure or StatusWrongPassword or StatusPasswordExpired or StatusPasswordMustChange or StatusAccountLockedOut;

    /// <summary>Reads one "\n"-terminated line (max 8 KB) from a stream.</summary>
    public static async Task<string?> ReadLineAsync(Stream s, CancellationToken ct)
    {
        var buf = new List<byte>(64);
        var one = new byte[1];
        while (true)
        {
            int n = await s.ReadAsync(one, ct);
            if (n == 0) return buf.Count == 0 ? null : Encoding.ASCII.GetString(buf.ToArray());
            if (one[0] == (byte)'\n') return Encoding.ASCII.GetString(buf.ToArray()).TrimEnd('\r');
            buf.Add(one[0]);
            if (buf.Count > 8192) throw new InvalidDataException("Line too long");
        }
    }
}
