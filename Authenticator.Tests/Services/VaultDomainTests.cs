using Authenticator.Services;

namespace Authenticator.Tests.Services;

public sealed class VaultDomainTests
{
    [Theory]
    [InlineData("https://www.GitHub.com/login", "github.com")]
    [InlineData("github.com/settings", "github.com")]
    [InlineData("HTTPS://Example.COM:8443/path", "example.com:8443")]
    [InlineData("http://sn", null)]
    [InlineData("https://sn", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void NormalizeDomain_Cases(string? input, string? expected)
    {
        Assert.Equal(expected, VaultDomain.NormalizeDomain(input));
    }

    [Theory]
    [InlineData("login.example.co.uk", "example.co.uk")]
    [InlineData("a.b.example.com", "example.com")]
    [InlineData("localhost", "localhost")]
    public void RegistrableDomain_HandlesMultiPartTlds(string host, string expected)
    {
        Assert.Equal(expected, VaultDomain.RegistrableDomain(host));
    }

    [Fact]
    public void ScoreMatch_Exact_Is100()
    {
        Assert.Equal(100, VaultDomain.ScoreMatch("https://github.com", "github.com"));
    }

    [Fact]
    public void ScoreMatch_Registrable_Is80()
    {
        Assert.Equal(80, VaultDomain.ScoreMatch("app.github.com", "api.github.com"));
    }

    [Fact]
    public void ScoreMatch_RegistrableLabel_Is60()
    {
        // same left-most label, different eTLD+1 style hosts → label score
        Assert.Equal(60, VaultDomain.ScoreMatch("foo.example.com", "foo.example.org"));
    }

    [Fact]
    public void ScoreMatch_None_Is0()
    {
        Assert.Equal(0, VaultDomain.ScoreMatch("alpha.com", "beta.com"));
    }

    [Fact]
    public void ScoreMatch_UsesEquivalenceGroups()
    {
        var group = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bank.com", "secure.bank.net" };
        var snap = new DomainEquivalenceSnapshot(new[] { group });
        Assert.Equal(100, VaultDomain.ScoreMatch("bank.com", "secure.bank.net", snap));
    }

    [Fact]
    public void ScoreItemMatch_ConsidersEquivalentDomainsText()
    {
        var score = VaultDomain.ScoreItemMatch(
            "portal.corp.example",
            primaryUrl: "https://other.com",
            equivalentDomainsText: "corp.example\nlegacy.example");
        Assert.Equal(80, score);
    }

    [Fact]
    public void ParseAndFormatDomainList_RoundTripsUnique()
    {
        var list = VaultDomain.ParseDomainList("a.com, b.com\na.com; https://www.c.com");
        Assert.Equal(new[] { "a.com", "b.com", "c.com" }, list);
        var formatted = VaultDomain.FormatDomainList(list);
        Assert.Contains("a.com", formatted, StringComparison.Ordinal);
        Assert.Contains("c.com", formatted, StringComparison.Ordinal);
    }
}
