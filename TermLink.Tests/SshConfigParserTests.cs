using TermLink.Core.Sessions;

namespace TermLink.Tests;

public class SshConfigParserTests
{
    [Fact]
    public void ParsesBasicHostEntries()
    {
        string config = """
            # 全局注释
            Host web1
                HostName 10.0.0.1
                Port 2222
                User deploy
                IdentityFile ~/.ssh/id_ed25519
                ServerAliveInterval 15
                Compression no

            Host db1 db2
                HostName db.internal
                User dba
                ProxyJump bastion
            """;

        List<SshConfigParser.Entry> entries = SshConfigParser.Parse(config);

        Assert.Equal(["web1", "db1", "db2"], entries.Select(e => e.Alias));
        SshConfigParser.Entry web1 = entries[0];
        Assert.Equal("10.0.0.1", web1.HostName);
        Assert.Equal(2222, web1.Port);
        Assert.Equal("deploy", web1.User);
        Assert.Equal("~/.ssh/id_ed25519", web1.IdentityFile);
        Assert.Equal(15, web1.ServerAliveInterval);
        Assert.False(web1.Compression);

        SshConfigParser.Entry db1 = entries[1];
        Assert.Equal("db.internal", db1.HostName);
        Assert.Equal("dba", db1.User);
        Assert.Equal("bastion", db1.ProxyJump);
    }

    [Fact]
    public void SkipsWildcardAndMatchBlocks()
    {
        string config = """
            Host *
                User default-user
                ServerAliveInterval 60

            Host real
                HostName real.example.com

            Match exec "true"
                User ignored

            Host after-match
                HostName after.example.com
            """;

        List<SshConfigParser.Entry> entries = SshConfigParser.Parse(config);

        Assert.Equal(["real", "after-match"], entries.Select(e => e.Alias));
        Assert.Equal("real.example.com", entries[0].HostName);
        Assert.Null(entries[0].User);
        Assert.Equal("after.example.com", entries[1].HostName);
        Assert.Null(entries[1].User);
    }

    [Fact]
    public void FirstValueWinsAndSupportsEqualsSyntax()
    {
        string config = """
            Host box
                HostName=first.example.com
                HostName second.example.com
                User = alice
                Port=2200
            """;

        List<SshConfigParser.Entry> entries = SshConfigParser.Parse(config);

        Assert.Single(entries);
        Assert.Equal("first.example.com", entries[0].HostName);
        Assert.Equal("alice", entries[0].User);
        Assert.Equal(2200, entries[0].Port);
    }

    [Fact]
    public void HandlesQuotesAndComments()
    {
        string config = """
            Host quoted
                HostName "quoted.example.com" # 行尾注释
                ProxyCommand ssh -W %h:%p 'jump host'
            """;

        List<SshConfigParser.Entry> entries = SshConfigParser.Parse(config);

        Assert.Single(entries);
        Assert.Equal("quoted.example.com", entries[0].HostName);
        Assert.Equal("ssh -W %h:%p jump host", entries[0].ProxyCommand);
    }

    [Fact]
    public void IgnoresInvalidPorts()
    {
        List<SshConfigParser.Entry> entries = SshConfigParser.Parse("Host h\n  Port abc\n  HostName h.example.com");

        Assert.Single(entries);
        Assert.Null(entries[0].Port);
        Assert.Equal("h.example.com", entries[0].HostName);
    }
}
