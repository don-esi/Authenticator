using Authenticator.Crypto;

namespace Authenticator.Tests.Infrastructure;

/// <summary>Isolated <see cref="LockCredentialStore"/> under a temp directory.</summary>
public sealed class TempLockStore : IDisposable
{
    private readonly string _dir;

    public TempLockStore()
    {
        _dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Authenticator.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        FilePath = System.IO.Path.Combine(_dir, "lock-credentials.bin");
        Store = new LockCredentialStore(FilePath);
        Keys = new VaultKeyService();
    }

    public string FilePath { get; }
    public LockCredentialStore Store { get; }
    public VaultKeyService Keys { get; }

    public void Dispose()
    {
        Keys.Clear();
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // Best-effort cleanup for flaky AV locks on Windows.
        }
    }
}
