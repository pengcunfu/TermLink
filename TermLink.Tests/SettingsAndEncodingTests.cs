using TermLink.Core.Settings;
using TermLink.Core.Ssh;

namespace TermLink.Tests;

public class SettingsAndEncodingTests
{
    [Fact]
    public void SettingsUpdateNormalizesAndPersists()
    {
        using var dir = new TempDir();
        string path = dir.File("config.json");
        var store = new SettingsStore(path);

        AppSettings current = store.Get();
        Assert.Equal("dark", current.Theme);
        Assert.Equal(50000, current.Terminal.Scrollback);

        current.Theme = "light";
        current.Terminal.FontSize = 999;
        current.Terminal.Scrollback = 1;
        current.Behavior.RightClickMode = "weird";
        AppSettings saved = store.Update(current);

        Assert.Equal("light", saved.Theme);
        Assert.Equal(40, saved.Terminal.FontSize);
        Assert.Equal(1000, saved.Terminal.Scrollback);
        Assert.Equal("menu", saved.Behavior.RightClickMode);

        AppSettings reloaded = new SettingsStore(path).Get();
        Assert.Equal("light", reloaded.Theme);
        Assert.Equal(40, reloaded.Terminal.FontSize);

        AppSettings reset = store.Reset();
        Assert.Equal("dark", reset.Theme);
        Assert.Equal(50000, reset.Terminal.Scrollback);
    }

    [Fact]
    public void SettingsCorruptFileFallsBackToDefaults()
    {
        using var dir = new TempDir();
        string path = dir.File("config.json");
        File.WriteAllText(path, "{ broken");

        Assert.Equal("dark", new SettingsStore(path).Get().Theme);
    }

    [Fact]
    public void EncodingResolutionCoversCommonSessionEncodings()
    {
        Assert.Equal(65001, SshConnectionManager.ResolveEncoding("utf-8").CodePage);
        Assert.Equal(65001, SshConnectionManager.ResolveEncoding(null).CodePage);
        Assert.Equal(936, SshConnectionManager.ResolveEncoding("gbk").CodePage);
        Assert.Equal(54936, SshConnectionManager.ResolveEncoding("gb18030").CodePage);
        Assert.Equal(950, SshConnectionManager.ResolveEncoding("big5").CodePage);
        Assert.Equal(65001, SshConnectionManager.ResolveEncoding("no-such-encoding").CodePage);

        byte[] gbkBytes = SshConnectionManager.ResolveEncoding("gbk").GetBytes("中文");
        Assert.Equal(new byte[] { 0xD6, 0xD0, 0xCE, 0xC4 }, gbkBytes);
    }
}
