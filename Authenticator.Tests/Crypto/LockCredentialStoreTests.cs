using Authenticator.Crypto;
using Authenticator.Tests.Infrastructure;

namespace Authenticator.Tests.Crypto;

public sealed class LockCredentialsTests
{
    [Fact]
    public void Flags_ReflectConfiguredMethods()
    {
        var c = new LockCredentials();
        Assert.False(c.HasUnlockMethod);
        Assert.Equal(0, c.UnlockMethodCount);

        c.PinSalt = Convert.ToBase64String(new byte[16]);
        c.PinHash = Convert.ToBase64String(new byte[32]);
        Assert.True(c.PinEnabled);
        Assert.True(c.HasUnlockMethod);
        Assert.Equal(1, c.UnlockMethodCount);

        c.YubiKeyPublicId = "cccccc";
        Assert.True(c.YubiKeyEnabled);
        Assert.Equal(2, c.UnlockMethodCount);

        c.HelloEnabled = true;
        c.HelloKek = Convert.ToBase64String(new byte[32]);
        c.HelloDekWrap = "wrap";
        Assert.True(c.HelloUnlockEnabled);
        Assert.Equal(3, c.UnlockMethodCount);
    }
}

public sealed class LockCredentialStoreTests
{
    [Fact]
    public void SetPin_ThenUnlock_Succeeds_WrongPinFails()
    {
        using var tmp = new TempLockStore();
        tmp.Keys.CreateDek();
        tmp.Store.SetPin("246810", tmp.Keys);

        tmp.Keys.Clear();
        Assert.False(tmp.Keys.IsUnlocked);

        Assert.False(tmp.Store.TryUnlockWithPin("000000", tmp.Keys));
        Assert.False(tmp.Keys.IsUnlocked);

        Assert.True(tmp.Store.TryUnlockWithPin("246810", tmp.Keys));
        Assert.True(tmp.Keys.IsUnlocked);
    }

    [Fact]
    public void SetPin_RejectsShortPin()
    {
        using var tmp = new TempLockStore();
        tmp.Keys.CreateDek();
        Assert.Throws<ArgumentException>(() => tmp.Store.SetPin("123", tmp.Keys));
    }

    [Fact]
    public void ClearPin_Blocked_WhenLastEncryptedMethod()
    {
        using var tmp = new TempLockStore();
        tmp.Keys.CreateDek();
        tmp.Store.SetPin("246810", tmp.Keys);

        Assert.Throws<InvalidOperationException>(() => tmp.Store.ClearPin());
    }

    [Fact]
    public void HelloUnlock_RoundTrips_AfterSetHello()
    {
        using var tmp = new TempLockStore();
        tmp.Keys.CreateDek();
        tmp.Store.SetHello(tmp.Keys);

        tmp.Keys.Clear();
        Assert.True(tmp.Store.TryUnlockWithHello(tmp.Keys));
        Assert.True(tmp.Keys.IsUnlocked);
    }

    [Fact]
    public void PersistReload_KeepsPinUnlock()
    {
        using var tmp = new TempLockStore();
        tmp.Keys.CreateDek();
        tmp.Store.SetPin("975310", tmp.Keys);
        tmp.Keys.Clear();

        var reloaded = new LockCredentialStore(tmp.FilePath);
        var keys = new VaultKeyService();
        Assert.True(reloaded.TryUnlockWithPin("975310", keys));
        Assert.True(keys.IsUnlocked);
        keys.Clear();
    }
}
