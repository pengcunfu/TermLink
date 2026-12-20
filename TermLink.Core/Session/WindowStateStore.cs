namespace TermLink.Core.WindowStates;

public sealed record WindowPlacement(double Left, double Top, double Width, double Height, bool Maximized);

/// <summary>主窗口位置与尺寸记忆（window.json）。</summary>
public sealed class WindowStateStore
{
    private readonly string _path;

    public WindowStateStore(string? path = null)
    {
        _path = path ?? AppPaths.WindowStateFile;
    }

    public WindowPlacement? Load()
    {
        try
        {
            return JsonFile.Read<WindowPlacement>(_path);
        }
        catch
        {
            return null;
        }
    }

    public void Save(WindowPlacement placement)
    {
        try
        {
            JsonFile.Write(_path, placement);
        }
        catch
        {
            // 窗口状态保存失败不影响关闭流程
        }
    }
}
