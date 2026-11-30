using Authenticator.Services;
using Authenticator.Tests.Infrastructure;

namespace Authenticator.Tests.Services;

public sealed class PasswordGeneratorServiceTests
{
    [Fact]
    public void Generate_RespectsLengthAndCharset()
    {
        var opts = new PasswordGeneratorOptions
        {
            Length = 24,
            Upper = true,
            Lower = true,
            Digits = true,
            Symbols = true,
            ExcludeAmbiguous = true
        };

        var pwd = PasswordGeneratorService.Generate(opts);
        Assert.Equal(24, pwd.Length);
        Assert.Contains(pwd, c => char.IsUpper(c));
        Assert.Contains(pwd, c => char.IsLower(c));
        Assert.Contains(pwd, c => char.IsDigit(c));
        Assert.Contains(pwd, c => "!@#$%^&*-_=+?".Contains(c));
        Assert.DoesNotContain('O', pwd);
        Assert.DoesNotContain('0', pwd);
        Assert.DoesNotContain('l', pwd);
        Assert.DoesNotContain('1', pwd);
        Assert.DoesNotContain('I', pwd);
    }

    [Fact]
    public void Generate_ClampsLength()
    {
        Assert.Equal(4, PasswordGeneratorService.Generate(new PasswordGeneratorOptions { Length = 1 }).Length);
        Assert.Equal(128, PasswordGeneratorService.Generate(new PasswordGeneratorOptions { Length = 500 }).Length);
    }

    [Fact]
    public void Generate_Works_WithSinglePool()
    {
        var pwd = PasswordGeneratorService.Generate(new PasswordGeneratorOptions
        {
            Length = 16,
            Upper = false,
            Lower = true,
            Digits = false,
            Symbols = false
        });
        Assert.Equal(16, pwd.Length);
        Assert.All(pwd, c => Assert.True(char.IsLower(c)));
    }

    [Fact]
    public void Generate_ProducesUniqueSamples()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < 50; i++)
            set.Add(PasswordGeneratorService.Generate());
        Assert.True(set.Count >= 45, $"Expected high uniqueness; got {set.Count}/50 unique.");
    }

    [Fact]
    public void Generate_Throughput_MeetsBudget()
    {
        var opts = new PasswordGeneratorOptions { Length = 32 };
        var elapsed = PerformanceBudget.Measure(
            () => _ = PasswordGeneratorService.Generate(opts),
            iterations: 2_000);

        PerformanceBudget.AssertWithin(elapsed, TimeSpan.FromSeconds(1), "2k password generations");
    }
}
