using System.Security.Cryptography;
using Authenticator.Crypto;
using Authenticator.Tests.Infrastructure;

namespace Authenticator.Tests.Crypto;

public sealed class SecretProtectorTests
{
    [Fact]
    public void ProtectUnprotect_RoundTrips_Unicode()
    {
        var keys = new VaultKeyService();
        keys.CreateDek();
        var protector = new SecretProtector(keys);

        const string plain = "pässwörd 🔐 — multi\nline";
        var stored = protector.Protect(plain);

        Assert.StartsWith(SecretProtector.Prefix, stored, StringComparison.Ordinal);
        Assert.True(protector.IsEncrypted(stored));
        Assert.Equal(plain, protector.Unprotect(stored));
    }

    [Fact]
    public void Protect_ProducesDistinctCiphertext()
    {
        var keys = new VaultKeyService();
        keys.CreateDek();
        var protector = new SecretProtector(keys);

        var a = protector.Protect("same");
        var b = protector.Protect("same");
        Assert.NotEqual(a, b);
        Assert.Equal("same", protector.Unprotect(a));
        Assert.Equal("same", protector.Unprotect(b));
    }

    [Fact]
    public void Unprotect_Passthrough_ForLegacyPlaintext()
    {
        var keys = new VaultKeyService();
        keys.CreateDek();
        var protector = new SecretProtector(keys);

        Assert.False(protector.IsEncrypted("legacy-secret"));
        Assert.Equal("legacy-secret", protector.Unprotect("legacy-secret"));
    }

    [Fact]
    public void Unprotect_Fails_WithWrongDek()
    {
        var keysA = new VaultKeyService();
        keysA.CreateDek();
        var cipher = new SecretProtector(keysA).Protect("secret");

        var keysB = new VaultKeyService();
        keysB.CreateDek();
        Assert.ThrowsAny<CryptographicException>(() => new SecretProtector(keysB).Unprotect(cipher));
    }

    [Fact]
    public void Protect_RequiresUnlockedVault()
    {
        var keys = new VaultKeyService();
        var protector = new SecretProtector(keys);
        Assert.Throws<InvalidOperationException>(() => protector.Protect("x"));
    }

    [Fact]
    public void BulkProtectUnprotect_MeetsBudget()
    {
        var keys = new VaultKeyService();
        keys.CreateDek();
        var protector = new SecretProtector(keys);
        var payload = new string('x', 256);

        var elapsed = PerformanceBudget.Measure(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                var c = protector.Protect(payload);
                _ = protector.Unprotect(c);
            }
        });

        PerformanceBudget.AssertWithin(elapsed, TimeSpan.FromSeconds(2), "200 AES-GCM protect/unprotect pairs");
    }
}
