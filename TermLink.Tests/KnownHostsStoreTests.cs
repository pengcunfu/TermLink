using System.Security.Cryptography;
using TermLink.Core.KnownHosts;

namespace TermLink.Tests;

public class KnownHostsStoreTests
{
    [Fact]
    public void CheckTrustChangeAndRemove()
    {
        using var dir = new TempDir();
        string path = dir.File("known_hosts.json");
        var store = new KnownHostsStore(path);

        HostKeyCheckResult unknown = store.Check("10.0.0.1", 22, "ssh-ed25519", "SHA256:aaa");
        Assert.Equal(HostKeyVerdict.Unknown, unknown.Verdict);

        store.Trust("10.0.0.1", 22, "ssh-ed25519", "SHA256:aaa", "AAAA");

        Assert.Equal(HostKeyVerdict.Trusted, store.Check("10.0.0.1", 22, "ssh-ed25519", "SHA256:aaa").Verdict);
        HostKeyCheckResult changed = store.Check("10.0.0.1", 22, "ssh-ed25519", "SHA256:bbb");
        Assert.Equal(HostKeyVerdict.Changed, changed.Verdict);
        Assert.Equal("SHA256:aaa", changed.Existing?.Fingerprint);

        // 不同端口视为不同主机
        Assert.Equal(HostKeyVerdict.Unknown, store.Check("10.0.0.1", 2222, "ssh-ed25519", "SHA256:aaa").Verdict);

        var reloaded = new KnownHostsStore(path);
        Assert.Single(reloaded.List());
        Assert.True(reloaded.Remove("10.0.0.1", 22));
        Assert.Empty(reloaded.List());
    }

    [Fact]
    public void ImportOpenSshKnownHosts()
    {
        using var dir = new TempDir();
        var store = new KnownHostsStore(dir.File("known_hosts.json"));
        byte[] key = RandomNumberGenerator.GetBytes(51);
        string keyBase64 = Convert.ToBase64String(key);
        string fingerprint = KnownHostsStore.ComputeFingerprint(key);
        string content = $"""
            # comment
            example.com ssh-ed25519 {keyBase64}
            [10.0.0.2]:2222 ssh-ed25519 {keyBase64}
            host1,host2 ssh-rsa {keyBase64}
            @cert-authority *.example.com ssh-rsa {keyBase64}
            """;

        int count = store.ImportOpenSsh(content);

        Assert.Equal(4, count);
        Assert.Equal(HostKeyVerdict.Trusted, store.Check("example.com", 22, "ssh-ed25519", fingerprint).Verdict);
        Assert.Equal(HostKeyVerdict.Trusted, store.Check("10.0.0.2", 2222, "ssh-ed25519", fingerprint).Verdict);
        Assert.Equal(HostKeyVerdict.Trusted, store.Check("host1", 22, "ssh-rsa", fingerprint).Verdict);
        Assert.Equal(HostKeyVerdict.Trusted, store.Check("host2", 22, "ssh-rsa", fingerprint).Verdict);
    }

    [Fact]
    public void FingerprintIsOpenSshSha256Format()
    {
        byte[] key = [1, 2, 3, 4, 5];
        string fp = KnownHostsStore.ComputeFingerprint(key);

        Assert.StartsWith("SHA256:", fp);
        Assert.DoesNotContain("=", fp);
        string expected = "SHA256:" + Convert.ToBase64String(SHA256.HashData(key)).TrimEnd('=');
        Assert.Equal(expected, fp);
    }
}
