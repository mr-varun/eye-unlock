using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EyeUnlock.Core.Storage;

/// <summary>Encrypts and decrypts small secrets. On Windows the service uses DPAPI as SYSTEM.</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plain, byte[] entropy);
    byte[] Unprotect(byte[] cipher, byte[] entropy);
}

public sealed class SavedCredential
{
    public string UserName { get; set; } = "";
    public string Domain { get; set; } = "";
    public string Password { get; set; } = "";
    public string Sid { get; set; } = "";
    public DateTime SavedUtc { get; set; } = DateTime.UtcNow;
    /// <summary>Set when Windows rejected the password (for example after a password change).</summary>
    public bool NeedsUpdate { get; set; }
}

/// <summary>
/// Files under one folder, each encrypted with the protector and a per-file entropy string.
/// Writes go to a temp file first and are then moved into place.
/// </summary>
public sealed class SecureStore
{
    private readonly string _folder;
    private readonly ISecretProtector _protector;

    public const string TemplateFile = "template.bin";
    public const string CredentialFile = "credential.bin";

    public SecureStore(string folder, ISecretProtector protector)
    {
        _folder = folder; _protector = protector;
        Directory.CreateDirectory(folder);
    }

    private static byte[] Entropy(string name) => SHA256.HashData(Encoding.UTF8.GetBytes("EyeUnlock/v1/" + name));

    public void Write(string name, string text)
    {
        var plain = Encoding.UTF8.GetBytes(text);
        try
        {
            var cipher = _protector.Protect(plain, Entropy(name));
            var path = Path.Combine(_folder, name);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, cipher);
            File.Move(tmp, path, overwrite: true);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public string? Read(string name)
    {
        var path = Path.Combine(_folder, name);
        if (!File.Exists(path)) return null;
        var plain = _protector.Unprotect(File.ReadAllBytes(path), Entropy(name));
        try { return Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public void Delete(string name)
    {
        var path = Path.Combine(_folder, name);
        if (!File.Exists(path)) return;
        // overwrite before deleting, so the old ciphertext isn't left on disk in place
        try { var len = new FileInfo(path).Length; File.WriteAllBytes(path, RandomNumberGenerator.GetBytes((int)Math.Min(len, 1 << 20))); } catch { }
        File.Delete(path);
    }

    public bool Exists(string name) => File.Exists(Path.Combine(_folder, name));

    public void WriteJson<T>(string name, T value) => Write(name, JsonSerializer.Serialize(value));
    public T? ReadJson<T>(string name) { var s = Read(name); return s == null ? default : JsonSerializer.Deserialize<T>(s); }
}

/// <summary>AES-GCM protector with a key in memory. Only for tests and for trying things on non-Windows machines.</summary>
public sealed class TestOnlyProtector : ISecretProtector
{
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    public byte[] Protect(byte[] plain, byte[] entropy)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, plain, cipher, tag, entropy);
        return nonce.Concat(tag).Concat(cipher).ToArray();
    }
    public byte[] Unprotect(byte[] data, byte[] entropy)
    {
        var plain = new byte[data.Length - 28];
        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain, entropy);
        return plain;
    }
}
