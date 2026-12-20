using TermLink.Core.Vault;

namespace TermLink.Tests;

public class VaultServiceTests
{
    [Fact]
    public void DpapiModeStoresAndReloadsSecrets()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var dir = new TempDir();
        string path = dir.File("vault.dat");
        var vault = new VaultService(path);

        string id = vault.SetSecret("", "password", "s3cret", "测试密码");
        Assert.Equal("s3cret", vault.GetSecret(id));
        Assert.False(vault.Status().Locked);
        Assert.Equal(1, vault.Status().EntryCount);

        // 明文不应出现在磁盘文件里
        Assert.DoesNotContain("s3cret", File.ReadAllText(path));

        var reloaded = new VaultService(path);
        Assert.Equal("s3cret", reloaded.GetSecret(id));
        Assert.True(reloaded.DeleteSecret(id));
        Assert.Null(reloaded.GetSecret(id));
    }

    [Fact]
    public void MasterPasswordLockUnlockAndWrongPassword()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var dir = new TempDir();
        string path = dir.File("vault.dat");
        var vault = new VaultService(path);
        vault.SetSecret("cred_1", "password", "p@ss");
        vault.SetMasterPassword("master-pw-123");

        Assert.True(vault.Status().HasMasterPassword);
        Assert.Equal("master", vault.Status().Mode);
        Assert.False(vault.Status().Locked);

        vault.Lock();
        Assert.True(vault.Status().Locked);
        Assert.Throws<VaultLockedException>(() => vault.SetSecret("x", "password", "y"));
        Assert.Throws<VaultLockedException>(() => vault.GetSecret("cred_1"));

        Assert.Throws<VaultPasswordException>(() => vault.Unlock("wrong-password"));
        Assert.True(vault.Status().Locked);

        vault.Unlock("master-pw-123");
        Assert.False(vault.Status().Locked);
        Assert.Equal("p@ss", vault.GetSecret("cred_1"));

        // 重启后主密码模式保持锁定
        var reloaded = new VaultService(path);
        Assert.True(reloaded.Status().Locked);
        Assert.True(reloaded.Status().HasMasterPassword);
        reloaded.Unlock("master-pw-123");
        Assert.Equal("p@ss", reloaded.GetSecret("cred_1"));

        reloaded.RemoveMasterPassword();
        Assert.False(reloaded.Status().HasMasterPassword);
        Assert.Equal("p@ss", new VaultService(path).GetSecret("cred_1"));
    }

    [Fact]
    public void RejectsShortMasterPassword()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var dir = new TempDir();
        var vault = new VaultService(dir.File("vault.dat"));
        Assert.Throws<ArgumentException>(() => vault.SetMasterPassword("123"));
    }

    [Fact]
    public void SecretRefRoundTrip()
    {
        Assert.Equal("cred_1", SecretRef.TryGetId(SecretRef.Create("cred_1")));
        Assert.Null(SecretRef.TryGetId(null));
        Assert.Null(SecretRef.TryGetId("plain"));
        Assert.Null(SecretRef.TryGetId("vault://"));
    }
}
