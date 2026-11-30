using System.Security.Cryptography;
using Authenticator.Crypto;
using Authenticator.Tests.Infrastructure;

namespace Authenticator.Tests.Crypto;

public sealed class VaultKeyServiceTests
{
    [Fact]
    public void CreateDek_UnlocksAndClears()
    {
        var keys = new VaultKeyService();
        Assert.False(keys.IsUnlocked);

        var dek = keys.CreateDek();
        Assert.Equal(VaultKeyService.DekSize, dek.Length);
        Assert.True(keys.IsUnlocked);
        Assert.Equal(dek, keys.RequireDek());

        keys.Clear();
        Assert.False(keys.IsUnlocked);
        Assert.Throws<InvalidOperationException>(() => keys.RequireDek());
    }

    [Fact]
    public void SetDek_RejectsWrongLength()
    {
        var keys = new VaultKeyService();
        Assert.Throws<ArgumentException>(() => keys.SetDek(new byte[16]));
    }

    [Fact]
    public void WrapUnwrap_RoundTrips()
    {
        var kek = RandomNumberGenerator.GetBytes(VaultKeyService.DekSize);
        var dek = RandomNumberGenerator.GetBytes(VaultKeyService.DekSize);

        var wrap = VaultKeyService.WrapKey(kek, dek);
        var unwrapped = VaultKeyService.UnwrapKey(kek, wrap);

        Assert.Equal(dek, unwrapped);
        Assert.NotEqual(wrap, Convert.ToBase64String(dek));
    }

    [Fact]
    public void Unwrap_Fails_WithWrongKek()
    {
        var kek = RandomNumberGenerator.GetBytes(VaultKeyService.DekSize);
        var wrong = RandomNumberGenerator.GetBytes(VaultKeyService.DekSize);
        var dek = RandomNumberGenerator.GetBytes(VaultKeyService.DekSize);
        var wrap = VaultKeyService.WrapKey(kek, dek);

        Assert.ThrowsAny<CryptographicException>(() => VaultKeyService.UnwrapKey(wrong, wrap));
    }

    [Fact]
    public void Unwrap_Fails_OnTruncatedBlob()
    {
        var kek = RandomNumberGenerator.GetBytes(VaultKeyService.DekSize);
        Assert.ThrowsAny<CryptographicException>(
            () => VaultKeyService.UnwrapKey(kek, Convert.ToBase64String(new byte[10])));
    }

    [Fact]
    public void DerivePinKek_IsDeterministic_AndSensitiveToPin()
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var a = VaultKeyService.DerivePinKek("2468", salt);
        var b = VaultKeyService.DerivePinKek("2468", salt);
        var c = VaultKeyService.DerivePinKek("2469", salt);

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(VaultKeyService.DekSize, a.Length);
    }

    [Fact]
    public void PinWrap_UnlockPath_RoundTrips()
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var pin = "135790";
        var kek = VaultKeyService.DerivePinKek(pin, salt);
        var dek = RandomNumberGenerator.GetBytes(VaultKeyService.DekSize);

        var wrap = VaultKeyService.WrapKey(kek, dek);
        var unwrapped = VaultKeyService.UnwrapKey(VaultKeyService.DerivePinKek(pin, salt), wrap);
        Assert.Equal(dek, unwrapped);
    }

    [Fact]
    public void DerivePinKek_MeetsLatencyBudget()
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var elapsed = PerformanceBudget.Measure(
            () => _ = VaultKeyService.DerivePinKek("246810", salt),
            iterations: 3);

        // 100k PBKDF2 iterations × 3 — allow headroom on slower CI boxes.
        PerformanceBudget.AssertWithin(elapsed, TimeSpan.FromSeconds(5), "3× DerivePinKek (100k PBKDF2)");
    }
}
