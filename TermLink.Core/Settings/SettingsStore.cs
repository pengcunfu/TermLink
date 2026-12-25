using System.Text.Json;

namespace TermLink.Core.Settings;

/// <summary>全局设置读写（config.json）。缺失字段自动补默认值，写入走原子替换。</summary>
public sealed class SettingsStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private AppSettings _current;

    public SettingsStore(string? path = null)
    {
        _path = path ?? AppPaths.SettingsFile;
        _current = LoadCore();
    }

    public AppSettings Current
    {
        get
        {
            lock (_gate)
                return Clone(_current);
        }
    }

    public AppSettings Get() => Current;

    public AppSettings Update(AppSettings settings)
    {
        AppSettings normalized = Normalize(settings);
        lock (_gate)
        {
            _current = normalized;
            JsonFile.Write(_path, _current);
            return Clone(_current);
        }
    }

    public AppSettings Reset()
    {
        lock (_gate)
        {
            _current = new AppSettings();
            JsonFile.Write(_path, _current);
            return Clone(_current);
        }
    }

    private AppSettings LoadCore()
    {
        try
        {
            AppSettings? loaded = JsonFile.Read<AppSettings>(_path);
            if (loaded is not null)
                return Normalize(loaded);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // 配置损坏时退回默认值，不阻塞启动
        }
        return new AppSettings();
    }

    private static AppSettings Normalize(AppSettings s)
    {
        s.Theme = s.Theme is "light" ? "light" : "dark";
        s.Language = string.IsNullOrWhiteSpace(s.Language) ? "zh-CN" : s.Language;
        s.Terminal ??= new TerminalSettings();
        s.Behavior ??= new BehaviorSettings();
        s.Security ??= new SecuritySettings();
        s.Agent ??= new AgentSettings();
        s.Agent.ClaudePath ??= "";
        s.Agent.ExtraArgs ??= "";

        s.Terminal.FontSize = Math.Clamp(s.Terminal.FontSize, 8, 40);
        if (string.IsNullOrWhiteSpace(s.Terminal.FontFamily))
            s.Terminal.FontFamily = new TerminalSettings().FontFamily;
        s.Terminal.Scrollback = Math.Clamp(s.Terminal.Scrollback, 1000, 500000);
        s.Terminal.LineHeight = Math.Clamp(s.Terminal.LineHeight, 1.0, 2.0);
        s.Behavior.RightClickMode = s.Behavior.RightClickMode is "paste" ? "paste" : "menu";
        s.Security.AutoLockMinutes = Math.Clamp(s.Security.AutoLockMinutes, 0, 1440);
        s.Security.ClipboardClearSeconds = Math.Clamp(s.Security.ClipboardClearSeconds, 5, 600);
        return s;
    }

    private static AppSettings Clone(AppSettings s) =>
        JsonSerializer.Deserialize<AppSettings>(JsonFile.Serialize(s), JsonFile.Options) ?? new AppSettings();
}
