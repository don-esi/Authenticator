using System.Text.RegularExpressions;
using Authenticator.Crypto;
using Authenticator.Tests.Infrastructure;
using OtpNet;

namespace Authenticator.Tests.Crypto;

public sealed class TotpGeneratorTests
{
    // RFC 6238 Appendix B — SHA-1 key (ASCII) as Base32.
    private const string RfcSha1SecretBase32 = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
    private const string RfcSha256SecretBase32 = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZA====";
    private const string RfcSha512SecretBase32 = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNA=";

    [Theory]
    [InlineData(59L, "94287082")]
    [InlineData(1111111109L, "07081804")]
    [InlineData(1111111111L, "14050471")]
    [InlineData(1234567890L, "89005924")]
    [InlineData(2000000000L, "69279037")]
    [InlineData(20000000000L, "65353130")]
    public void TryGenerate_MatchesRfc6238_Sha1_8Digits(long unixSeconds, string expected)
    {
        var at = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime;
        var code = TotpGenerator.TryGenerate(RfcSha1SecretBase32, "SHA1", digits: 8, period: 30, at);
        Assert.Equal(expected, code);
    }

    [Theory]
    [InlineData(59L, "46119246")]
    [InlineData(1111111109L, "68084774")]
    [InlineData(1111111111L, "67062674")]
    [InlineData(1234567890L, "91819424")]
    [InlineData(2000000000L, "90698825")]
    [InlineData(20000000000L, "77737706")]
    public void TryGenerate_MatchesRfc6238_Sha256_8Digits(long unixSeconds, string expected)
    {
        var at = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime;
        var code = TotpGenerator.TryGenerate(RfcSha256SecretBase32, "SHA256", digits: 8, period: 30, at);
        Assert.Equal(expected, code);
    }

    [Theory]
    [InlineData(59L, "90693936")]
    [InlineData(1111111109L, "25091201")]
    [InlineData(1111111111L, "99943326")]
    [InlineData(1234567890L, "93441116")]
    [InlineData(2000000000L, "38618901")]
    [InlineData(20000000000L, "47863826")]
    public void TryGenerate_MatchesRfc6238_Sha512_8Digits(long unixSeconds, string expected)
    {
        var at = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime;
        var code = TotpGenerator.TryGenerate(RfcSha512SecretBase32, "SHA512", digits: 8, period: 30, at);
        Assert.Equal(expected, code);
    }

    [Fact]
    public void TryGenerate_NormalizesSpacesAndDashes()
    {
        var spaced = "GEZD GNBV GY3T QOJQ GEZD GNBV GY3T QOJQ";
        var dashed = "GEZD-GNBV-GY3T-QOJQ-GEZD-GNBV-GY3T-QOJQ";
        var at = DateTimeOffset.FromUnixTimeSeconds(59).UtcDateTime;

        Assert.Equal("94287082", TotpGenerator.TryGenerate(spaced, "SHA1", 8, 30, at));
        Assert.Equal("94287082", TotpGenerator.TryGenerate(dashed, "SHA1", 8, 30, at));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-valid-base32!!!")]
    public void TryGenerate_ReturnsNull_ForBadSecrets(string? secret)
    {
        Assert.Null(TotpGenerator.TryGenerate(secret, "SHA1", 6, 30));
    }

    [Fact]
    public void TryGenerate_DefaultsDigitsAndPeriod()
    {
        var code = TotpGenerator.TryGenerate(RfcSha1SecretBase32, null, digits: 0, period: 0);
        Assert.NotNull(code);
        Assert.Matches(new Regex(@"^\d{6}$"), code!);
    }

    [Fact]
    public void TryGenerate_MatchesLiveOtpNet()
    {
        var secretBytes = Base32Encoding.ToBytes(RfcSha1SecretBase32);
        var expected = new Totp(secretBytes, step: 30, mode: OtpHashMode.Sha1, totpSize: 6).ComputeTotp();
        var actual = TotpGenerator.TryGenerate(RfcSha1SecretBase32, "SHA1", 6, 30);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void GetSecondsRemaining_IsWithinPeriod()
    {
        var remaining = TotpGenerator.GetSecondsRemaining(30);
        Assert.InRange(remaining, 0.0001, 30.0);
    }

    [Theory]
    [InlineData(30, 10)]
    [InlineData(30, 0)]
    [InlineData(0, 10)]
    public void GetDelayMsUntilUsableWindow_NeverNegative(int period, int minRemaining)
    {
        var delay = TotpGenerator.GetDelayMsUntilUsableWindow(period, minRemaining);
        Assert.True(delay >= 0);
        if (minRemaining <= 0)
            Assert.Equal(0, delay);
    }

    [Fact]
    public void TryGenerate_Throughput_MeetsBudget()
    {
        // Warm correctness check then measure bulk generation.
        Assert.NotNull(TotpGenerator.TryGenerate(RfcSha1SecretBase32, "SHA1", 6, 30));

        var elapsed = PerformanceBudget.Measure(
            () => _ = TotpGenerator.TryGenerate(RfcSha1SecretBase32, "SHA1", 6, 30),
            iterations: 5_000);

        PerformanceBudget.AssertWithin(elapsed, TimeSpan.FromSeconds(2), "5k TOTP generations");
    }
}
