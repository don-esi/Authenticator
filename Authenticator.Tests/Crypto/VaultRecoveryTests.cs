using System.Security.Cryptography;
using Authenticator.Crypto;
using Authenticator.Tests.Infrastructure;

namespace Authenticator.Tests.Crypto;

public sealed class VaultRecoveryTests
{
    [Fact]
    public void GenerateRecoveryKey_Is64HexChars()
    {
        var key = VaultRecovery.GenerateRecoveryKey();
        Assert.Equal(64, key.Length);
        Assert.Matches("^[0-9a-f]{64}$", key);
        Assert.NotEqual(VaultRecovery.GenerateRecoveryKey(), key);
    }

    [Fact]
    public void Fingerprint_IsStable_AndPrefixMatches()
    {
        var dek = RandomNumberGenerator.GetBytes(VaultKeyService.DekSize);
        var fp = VaultRecovery.Fingerprint(dek);
        Assert.Equal(64, fp.Length);
        Assert.Equal(fp[..8], VaultRecovery.FingerprintPrefix(dek, 8));
        Assert.Equal(fp, VaultRecovery.Fingerprint((byte[])dek.Clone()));
    }

    [Fact]
    public void WrapUnwrap_WithRecoveryKey_RoundTrips()
    {
        var dek = RandomNumberGenerator.GetBytes(VaultKeyService.DekSize);
        var recovery = VaultRecovery.GenerateRecoveryKey();

        var (wrap, salt) = VaultRecovery.WrapWithRecoveryKey(dek, recovery);
        var restored = VaultRecovery.UnwrapWithRecoveryKey(wrap, salt, recovery);
        Assert.Equal(dek, restored);
    }

    [Fact]
    public void Unwrap_Fails_WithWrongRecoveryKey()
    {
        var dek = RandomNumberGenerator.GetBytes(VaultKeyService.DekSize);
        var (wrap, salt) = VaultRecovery.WrapWithRecoveryKey(dek, VaultRecovery.GenerateRecoveryKey());

        Assert.ThrowsAny<CryptographicException>(
            () => VaultRecovery.UnwrapWithRecoveryKey(wrap, salt, VaultRecovery.GenerateRecoveryKey()));
    }

    [Fact]
    public void DeriveRecoveryKek_MeetsLatencyBudget()
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = VaultRecovery.GenerateRecoveryKey();

        var elapsed = PerformanceBudget.Measure(
            () => _ = VaultRecovery.DeriveRecoveryKek(key, salt),
            iterations: 2);

        // 200k PBKDF2 × 2
        PerformanceBudget.AssertWithin(elapsed, TimeSpan.FromSeconds(6), "2× DeriveRecoveryKek (200k PBKDF2)");
    }
}
