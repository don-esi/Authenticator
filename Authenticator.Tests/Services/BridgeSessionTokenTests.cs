using System.Security.AccessControl;
using System.Security.Principal;
using Authenticator.Services;

namespace Authenticator.Tests.Services;

public sealed class BridgeSessionTokenTests
{
    [Fact]
    public void Generate_IsRandomAndUrlSafe()
    {
        var a = BridgeSessionToken.Generate();
        var b = BridgeSessionToken.Generate();
        Assert.NotEqual(a, b);
        Assert.Equal(43, a.Length);
        Assert.DoesNotContain('+', a);
        Assert.DoesNotContain('/', a);
        Assert.DoesNotContain('=', a);
    }

    [Fact]
    public void Matches_OnlyExactToken()
    {
        var token = BridgeSessionToken.Generate();
        Assert.True(BridgeSessionToken.Matches(token, token));
        Assert.False(BridgeSessionToken.Matches(token, BridgeSessionToken.Generate()));
        Assert.False(BridgeSessionToken.Matches(token, token[..^1]));
        Assert.False(BridgeSessionToken.Matches(token, null));
        Assert.False(BridgeSessionToken.Matches(token, ""));
        Assert.False(BridgeSessionToken.Matches(null, token));
    }

    [Fact]
    public void Write_CurrentUserOnlyProtectedAcl_AndReplacesAtomically()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AuthBridgeTokenTest-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, BridgeSessionToken.FileName);
        try
        {
            var first = BridgeSessionToken.Generate();
            BridgeSessionToken.Write(path, first);
            var second = BridgeSessionToken.Generate();
            BridgeSessionToken.Write(path, second);

            Assert.Equal(second, File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(dir));

            var security = new FileInfo(path).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
            using var me = WindowsIdentity.GetCurrent();
            var rule = Assert.Single(rules.Cast<FileSystemAccessRule>());
            Assert.Equal(me.User, rule.IdentityReference);
            Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
            Assert.False(rule.IsInherited);

            BridgeSessionToken.TryDelete(path);
            Assert.False(File.Exists(path));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
