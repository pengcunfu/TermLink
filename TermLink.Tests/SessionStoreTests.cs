using TermLink.Core.Sessions;

namespace TermLink.Tests;

public class SessionStoreTests
{
    [Fact]
    public void SaveGetUpdateAndPersist()
    {
        using var dir = new TempDir();
        string path = dir.File("sessions.json");
        string backups = dir.File("backups");
        var store = new SessionStore(path, backups);

        var session = new Session
        {
            Name = "web-01",
            Host = "10.0.0.1",
            Port = 2222,
            Username = "deploy",
            Auth = new AuthConfig { Type = "password", PasswordRef = "vault://cred_1" },
        };
        Session saved = store.Save(session);
        Assert.True(saved.CreatedAt > 0);
        Assert.Equal(saved.Id, session.Id);

        Session? loaded = new SessionStore(path, backups).Get(saved.Id);
        Assert.NotNull(loaded);
        Assert.Equal("web-01", loaded!.Name);
        Assert.Equal(2222, loaded.Port);
        Assert.Equal("vault://cred_1", loaded.Auth.PasswordRef);

        loaded.Name = "web-01-renamed";
        Session updated = store.Save(loaded);
        Assert.Equal(saved.CreatedAt, updated.CreatedAt);
        Assert.Equal("web-01-renamed", store.Get(saved.Id)!.Name);
    }

    [Fact]
    public void DeleteDuplicateAndMove()
    {
        using var dir = new TempDir();
        var store = new SessionStore(dir.File("sessions.json"), dir.File("backups"));
        Session a = store.Save(new Session { Name = "a", Host = "a.local" });
        Session b = store.Save(new Session { Name = "b", Host = "b.local" });
        SessionGroup group = store.SaveGroup(new SessionGroup { Name = "生产" });

        Assert.True(store.MoveSession(a.Id, group.Id));
        Assert.Equal(group.Id, store.Get(a.Id)!.GroupId);

        Session? copy = store.Duplicate(a.Id);
        Assert.NotNull(copy);
        Assert.NotEqual(a.Id, copy!.Id);
        Assert.Contains("副本", copy.Name);

        Assert.True(store.Delete(b.Id));
        Assert.Null(store.Get(b.Id));
        Assert.False(store.Delete(b.Id));
    }

    [Fact]
    public void DeleteGroupMovesChildrenToParent()
    {
        using var dir = new TempDir();
        var store = new SessionStore(dir.File("sessions.json"), dir.File("backups"));
        SessionGroup parent = store.SaveGroup(new SessionGroup { Name = "parent" });
        SessionGroup child = store.SaveGroup(new SessionGroup { Name = "child", ParentId = parent.Id });
        SessionGroup grandChild = store.SaveGroup(new SessionGroup { Name = "grand", ParentId = child.Id });
        Session session = store.Save(new Session { Name = "s", Host = "h", GroupId = child.Id });

        Assert.True(store.DeleteGroup(child.Id));

        SessionsDocument doc = store.Snapshot();
        Assert.Equal(parent.Id, doc.Groups.Single(g => g.Id == grandChild.Id).ParentId);
        Assert.Equal(parent.Id, doc.Sessions.Single(s => s.Id == session.Id).GroupId);
    }

    [Fact]
    public void ImportSshConfigCreatesSessionsAndResolvesProxyJump()
    {
        using var dir = new TempDir();
        var store = new SessionStore(dir.File("sessions.json"), dir.File("backups"));
        string config = """
            Host bastion
                HostName 1.2.3.4
                User jump
                Port 2200

            Host internal
                HostName 10.0.0.5
                User app
                ProxyJump bastion
                IdentityFile ~/.ssh/id_ed25519

            Host orphan
                HostName 10.0.0.6
                ProxyJump ops@gateway.example.com:2222
            """;

        ImportSshConfigResult result = store.ImportSshConfig(config);

        Assert.Equal(3, result.Imported);
        SessionsDocument doc = store.Snapshot();
        Session bastion = doc.Sessions.Single(s => s.Name == "bastion");
        Session internalSession = doc.Sessions.Single(s => s.Name == "internal");
        Session gateway = doc.Sessions.Single(s => s.Name == "ops@gateway.example.com:2222");

        Assert.Equal(2200, bastion.Port);
        Assert.Equal("publicKey", internalSession.Auth.Type);
        Assert.EndsWith(Path.Combine(".ssh", "id_ed25519"), internalSession.Auth.KeyPath);
        Assert.Equal([bastion.Id], internalSession.JumpHosts);

        Assert.Equal("gateway.example.com", gateway.Host);
        Assert.Equal(2222, gateway.Port);
        Assert.Equal("ops", gateway.Username);
        Assert.Equal([gateway.Id], doc.Sessions.Single(s => s.Name == "orphan").JumpHosts);

        // 重复导入时跳过已存在的同名会话
        ImportSshConfigResult second = store.ImportSshConfig(config);
        Assert.Equal(0, second.Imported);
        Assert.Equal(3, second.Skipped);
    }

    [Fact]
    public void CorruptFileIsBackedUpAndStartsEmpty()
    {
        using var dir = new TempDir();
        string path = dir.File("sessions.json");
        File.WriteAllText(path, "{ not valid json");

        var store = new SessionStore(path, dir.File("backups"));

        Assert.Empty(store.Snapshot().Sessions);
        Assert.NotEmpty(Directory.GetFiles(dir.File("backups"), "sessions.corrupt-*.json"));
    }
}
