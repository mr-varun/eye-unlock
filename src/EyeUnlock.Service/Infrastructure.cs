using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using EyeUnlock.Core.Storage;
using Microsoft.Win32;

namespace EyeUnlock.Service;

public static class AppPaths
{
    public static string DataDir { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "EyeUnlock");
    public static string LogDir => Path.Combine(DataDir, "logs");
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public const string RegistryKey = @"SOFTWARE\EyeUnlock";
}

/// <summary>DPAPI. Run as SYSTEM, "CurrentUser" scope means only SYSTEM can decrypt: administrators can't read it directly.</summary>
public sealed class DpapiProtector : ISecretProtector
{
    public byte[] Protect(byte[] plain, byte[] entropy) => ProtectedData.Protect(plain, entropy, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] cipher, byte[] entropy) => ProtectedData.Unprotect(cipher, entropy, DataProtectionScope.CurrentUser);
}

public static class Log
{
    private static readonly object Gate = new();
    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERROR", ex == null ? msg : msg + ": " + ex);

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {msg}";
        if (Environment.UserInteractive) Console.WriteLine(line);
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogDir);
                var file = Path.Combine(AppPaths.LogDir, "service.log");
                if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Move(file, file + ".old", true);
                File.AppendAllText(file, line + Environment.NewLine);
            }
        }
        catch { }
    }
}

public static class Security
{
    public static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    public static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    public static readonly SecurityIdentifier AuthUsers = new(WellKnownSidType.AuthenticatedUserSid, null);

    /// <summary>Creates the data folder so only SYSTEM and Administrators can touch it, with nothing inherited.</summary>
    public static void LockDownDataFolder(string dir)
    {
        var di = Directory.CreateDirectory(dir);
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { System, Admins })
            sec.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        sec.SetOwner(Admins);
        di.SetAccessControl(sec);
    }

    public static void SetEnrolledSid(string? sid)
    {
        using var key = Registry.LocalMachine.CreateSubKey(AppPaths.RegistryKey, true);
        if (sid == null) key.DeleteValue("EnrolledSid", false);
        else key.SetValue("EnrolledSid", sid, RegistryValueKind.String);
    }

    public static string? GetEnrolledSid()
    {
        using var key = Registry.LocalMachine.OpenSubKey(AppPaths.RegistryKey);
        return key?.GetValue("EnrolledSid") as string;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint clientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, System.Text.StringBuilder name, ref uint size);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    public static string? ClientProcessPath(SafeHandle pipe)
    {
        if (!GetNamedPipeClientProcessId(pipe.DangerousGetHandle(), out uint pid)) return null;
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new System.Text.StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    // ---- checking a Windows password without signing in ----
    private const int LOGON32_LOGON_INTERACTIVE = 2;
    private const int LOGON32_LOGON_NETWORK = 3;
    private const int LOGON32_PROVIDER_DEFAULT = 0;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LogonUserW(string user, string? domain, string password, int type, int provider, out IntPtr token);

    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    /// <summary>Returns the account's SID if the password is right, otherwise throws with Windows' reason.</summary>
    public static string VerifyPassword(string user, string domain, string password)
    {
        var attempts = new List<(string u, string? d, int type)>
        {
            (user, domain, LOGON32_LOGON_INTERACTIVE),
            (user, domain, LOGON32_LOGON_NETWORK),
        };
        if (user.Contains('@')) attempts.Add((user, null, LOGON32_LOGON_INTERACTIVE)); // Microsoft account as user@domain
        int lastError = 0;
        foreach (var (u, d, type) in attempts)
        {
            if (LogonUserW(u, d, password, type, LOGON32_PROVIDER_DEFAULT, out var token))
            {
                try { using var id = new WindowsIdentity(token); return id.User!.Value; }
                finally { CloseHandle(token); }
            }
            lastError = Marshal.GetLastWin32Error();
            if (lastError == 1326) break; // ERROR_LOGON_FAILURE: wrong name or password, don't keep trying
        }
        throw new Win32Exception(lastError);
    }
}
