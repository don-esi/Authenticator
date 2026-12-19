using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Authenticator.Services;

/// <summary>
/// Per-unlock shared secret for the loopback vault bridge (Phase H1).
/// Written to a current-user-only ACL'd file that Authenticator.NativeHost reads and presents on every request.
/// The browser extension never sees it.
/// </summary>
public static class BridgeSessionToken
{
    /// <summary>File name under %LocalAppData%\Authenticator\ (must match Authenticator.NativeHost).</summary>
    public const string FileName = "bridge-session.token";

    /// <summary>JSON property NativeHost adds to each forwarded request.</summary>
    public const string JsonProperty = "bridgeToken";

    /// <summary>New random token: 32 bytes, base64url (43 chars, no padding).</summary>
    public static string Generate()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        var token = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        CryptographicOperations.ZeroMemory(bytes);
        return token;
    }

    /// <summary>
    /// Writes <paramref name="token"/> to <paramref name="path"/> with a protected DACL granting only the current user.
    /// The file is created with that DACL (no inherited window) and swapped in atomically.
    /// </summary>
    public static void Write(string path, string token)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, $"{FileName}.{Guid.NewGuid():N}.tmp");

        var security = CreateCurrentUserOnlySecurity();
        try
        {
            using (var fs = new FileInfo(temp).Create(
                       FileMode.CreateNew,
                       FileSystemRights.FullControl,
                       FileShare.None,
                       bufferSize: 4096,
                       FileOptions.WriteThrough,
                       security))
            {
                var bytes = Encoding.ASCII.GetBytes(token);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }

            // Same-volume move keeps the explicit, protected DACL.
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best effort; the in-memory token is already invalidated.
        }
    }

    /// <summary>Constant-time token comparison (hashes first so length does not short-circuit).</summary>
    public static bool Matches(string? expected, string? presented)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(presented))
            return false;

        Span<byte> a = stackalloc byte[32];
        Span<byte> b = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(expected), a);
        SHA256.HashData(Encoding.UTF8.GetBytes(presented), b);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    /// <summary>DACL: protected (no inheritance), single FullControl ACE for the current user; owner = current user.</summary>
    public static FileSecurity CreateCurrentUserOnlySecurity()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("Current Windows user has no SID.");

        var security = new FileSecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(
            user,
            FileSystemRights.FullControl,
            InheritanceFlags.None,
            PropagationFlags.None,
            AccessControlType.Allow));
        return security;
    }
}
