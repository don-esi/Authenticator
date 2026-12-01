using System.Diagnostics;
using System.Security.Cryptography;
using Authenticator.Crypto;
using Authenticator.Tests.Infrastructure;

namespace Authenticator.Tests.Crypto;

/// <summary>
/// End-to-end effectiveness + timing report for the vault crypto stack.
/// Run with: dotnet test --project Authenticator.Tests -- --filter-trait "Category=Effectiveness"
/// </summary>
public sealed class CryptoEffectivenessSuite
{
    private readonly ITestOutputHelper _output;

    public CryptoEffectivenessSuite(ITestOutputHelper output) => _output = output;

    [Fact]
    [Trait("Category", "Effectiveness")]
    public void UnlockProtectRecover_Pipeline_IsSound()
    {
        using var tmp = new TempLockStore();
        var sw = Stopwatch.StartNew();

        // 1) Create session DEK + PIN wrap
        var dek = tmp.Keys.CreateDek();
        tmp.Store.SetPin("864200", tmp.Keys);
        var fingerprint = VaultRecovery.Fingerprint(dek);
        var recovery = VaultRecovery.GenerateRecoveryKey();
        var (recoveryWrap, recoverySalt) = VaultRecovery.WrapWithRecoveryKey(dek, recovery);

        // 2) Field seal while unlocked
        var protector = new SecretProtector(tmp.Keys);
        var sealedPassword = protector.Protect("hunter2-effectiveness");
        Assert.True(protector.IsEncrypted(sealedPassword));

        // 3) Lock
        tmp.Keys.Clear();
        Assert.False(tmp.Keys.IsUnlocked);

        // 4) Unlock with PIN and read secret
        Assert.True(tmp.Store.TryUnlockWithPin("864200", tmp.Keys));
        Assert.Equal("hunter2-effectiveness", new SecretProtector(tmp.Keys).Unprotect(sealedPassword));

        // 5) Lock again; enroll from recovery key on a fresh key service
        tmp.Keys.Clear();
        var enrolled = VaultRecovery.UnwrapWithRecoveryKey(recoveryWrap, recoverySalt, recovery);
        Assert.Equal(fingerprint, VaultRecovery.Fingerprint(enrolled));

        var joinKeys = new VaultKeyService();
        joinKeys.SetDek(enrolled);
        Assert.Equal("hunter2-effectiveness", new SecretProtector(joinKeys).Unprotect(sealedPassword));
        joinKeys.Clear();

        sw.Stop();
        _output.WriteLine($"Effectiveness pipeline completed in {sw.Elapsed.TotalMilliseconds:F1} ms");
        PerformanceBudget.AssertWithin(sw.Elapsed, TimeSpan.FromSeconds(8), "unlock/protect/recover pipeline");
    }

    [Fact]
    [Trait("Category", "Performance")]
    public void Report_CryptoOperationTimings()
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var dek = RandomNumberGenerator.GetBytes(VaultKeyService.DekSize);
        var kek = RandomNumberGenerator.GetBytes(VaultKeyService.DekSize);
        var recovery = VaultRecovery.GenerateRecoveryKey();

        Report("DerivePinKek×1", () => _ = VaultKeyService.DerivePinKek("246810", salt));
        Report("DeriveRecoveryKek×1", () => _ = VaultRecovery.DeriveRecoveryKek(recovery, salt));
        Report("WrapKey×100", () =>
        {
            for (var i = 0; i < 100; i++)
                _ = VaultKeyService.WrapKey(kek, dek);
        });
        Report("Totp×1000", () =>
        {
            for (var i = 0; i < 1000; i++)
                _ = TotpGenerator.TryGenerate("JBSWY3DPEHPK3PXP", "SHA1", 6, 30);
        });

        // Always passes — timings are the deliverable (budgets live in focused tests).
        Assert.True(true);
    }

    private void Report(string name, Action action)
    {
        action(); // warmup
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        _output.WriteLine($"{name}: {sw.Elapsed.TotalMilliseconds:F2} ms");
    }
}
