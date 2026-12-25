using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using TermLink.Core;
using TermLink.Core.Services;
using TermLink.Core.WindowStates;
using TermLink.Host.Infrastructure;
using TermLink.Host.WebView;
using WebView2 = Microsoft.Web.WebView2.Wpf.WebView2;

namespace TermLink.Host.WebShell;

/// <summary>主窗口：无边框 WPF 薄宿主 + 一个 WebView2 承载 Vue 界面。</summary>
public partial class WebShellWindow : Window
{
    public const string AppHost = "termlink.local";
    public const string AppOrigin = "https://termlink.local";

    private readonly WebView2 _browser = new();
    private Task? _initializeTask;
    private WebShellBridge? _bridge;
    private bool _environmentHeld;
    private bool _allowClose;
    private bool _closeConfirmed;
    private string? _lastFailure;
    private bool _restoreMaximized;
    private DispatcherTimer? _saveStateTimer;

    public WebShellWindow()
    {
        InitializeComponent();
        if (IsDevMode)
            Title = "燧岚终端 [开发模式]";
        _browser.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0xFF, 0x1E, 0x1E, 0x1E);
        BrowserHost.Children.Add(_browser);

        SourceInitialized += (_, _) => FramelessWindowFrame.Apply(this);
        StateChanged += (_, _) =>
        {
            PostWindowState();
            ScheduleSaveWindowState();
        };

        WindowStartupLocation = WindowStartupLocation.Manual;
        RestoreOrCenter();
        LocationChanged += (_, _) => ScheduleSaveWindowState();
        SizeChanged += (_, _) => ScheduleSaveWindowState();
    }

    private void RestoreOrCenter()
    {
        WindowPlacement? saved = CoreServices.WindowStates.Load();
        if (saved is not null && IsPlacementVisible(saved))
        {
            Width = Math.Max(MinWidth, saved.Width);
            Height = Math.Max(MinHeight, saved.Height);
            Left = saved.Left;
            Top = saved.Top;
            _restoreMaximized = saved.Maximized;
            return;
        }

        Rect area = SystemParameters.WorkArea;
        Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
    }

    private static bool IsPlacementVisible(WindowPlacement placement)
    {
        double virtualLeft = SystemParameters.VirtualScreenLeft;
        double virtualTop = SystemParameters.VirtualScreenTop;
        double virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
        double virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;
        double right = placement.Left + placement.Width;
        double bottom = placement.Top + placement.Height;

        return right > virtualLeft + 80
            && placement.Left < virtualRight - 80
            && bottom > virtualTop + 60
            && placement.Top < virtualBottom - 40;
    }

    private void ScheduleSaveWindowState()
    {
        if (_saveStateTimer is null)
        {
            _saveStateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _saveStateTimer.Tick += (_, _) =>
            {
                _saveStateTimer?.Stop();
                SaveWindowState();
            };
        }
        _saveStateTimer.Stop();
        _saveStateTimer.Start();
    }

    private void SaveWindowState()
    {
        try
        {
            WindowState state = WindowState;
            if (state == WindowState.Minimized)
                return;
            Rect bounds = state == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
                return;
            CoreServices.WindowStates.Save(new WindowPlacement(
                bounds.Left, bounds.Top, bounds.Width, bounds.Height, state == WindowState.Maximized));
        }
        catch
        {
            // 窗口状态保存失败不影响关闭流程
        }
    }

    public static string DevWebUiUrl =>
        Environment.GetEnvironmentVariable("TERMLINK_WEBUI_URL")?.Trim() ?? "";

    public static bool IsDevMode { get; } =
#if DEBUG
        true;
#else
        DevWebUiUrl.Length > 0;
#endif

    public bool IsTrustedOrigin(string? source)
    {
        if (string.IsNullOrWhiteSpace(source) || !Uri.TryCreate(source, UriKind.Absolute, out Uri? uri))
            return false;
        if (uri.Scheme == Uri.UriSchemeHttps && string.Equals(uri.Host, AppHost, StringComparison.OrdinalIgnoreCase))
            return true;

        string dev = DevWebUiUrl;
        if (dev.Length > 0 && Uri.TryCreate(dev, UriKind.Absolute, out Uri? devUri))
        {
            return uri.Scheme == devUri.Scheme
                && string.Equals(uri.Host, devUri.Host, StringComparison.OrdinalIgnoreCase)
                && uri.Port == devUri.Port;
        }
        return false;
    }

    public void MinimizeWindow() => WindowState = WindowState.Minimized;

    public bool ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        return WindowState == WindowState.Maximized;
    }

    public void CloseWindow(bool force = false)
    {
        if (force)
            _closeConfirmed = true;
        Close();
    }

    public void BeginWindowDrag() => FramelessWindowFrame.BeginDrag(this);

    public void BeginWindowResize(string edge) => FramelessWindowFrame.BeginResize(this, edge);

    private void PostWindowState()
    {
        _bridge?.PostEvent("window.stateChanged", new
        {
            state = WindowState switch
            {
                WindowState.Minimized => "minimized",
                WindowState.Maximized => "maximized",
                _ => "normal",
            },
            maximized = WindowState == WindowState.Maximized,
        });
    }

    public Task InitializeAsync() => _initializeTask ??= InitializeCoreAsync();

    private async Task InitializeCoreAsync()
    {
        try
        {
            try
            {
                string? version = CoreWebView2Environment.GetAvailableBrowserVersionString();
                if (string.IsNullOrWhiteSpace(version))
                    throw new InvalidOperationException("缺少 WebView2 运行时，请安装 Microsoft Edge WebView2 Runtime 后重试。");
            }
            catch (Exception ex)
            {
                ShowFailure("缺少系统组件", ex.Message);
                return;
            }

            CoreWebView2Environment environment = await WebView2EnvironmentFactory.GetSharedAsync().ConfigureAwait(true);
            Task ensureTask = _browser.EnsureCoreWebView2Async(environment);
            Task completed = await Task.WhenAny(ensureTask, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(true);
            if (!ReferenceEquals(completed, ensureTask))
                throw new TimeoutException("界面初始化超时（10 秒）。请检查是否有另一个 TermLink 实例占用同一用户数据目录。");
            await ensureTask.ConfigureAwait(true);

            CoreWebView2 core = _browser.CoreWebView2 ?? throw new InvalidOperationException("界面核心未就绪");
            WebView2EnvironmentFactory.AddRef();
            _environmentHeld = true;

            ConfigureCore(core);

            _bridge = new WebShellBridge(core, this);
            _bridge.Attach();
            _ = _bridge.Ready.ContinueWith(
                _ => Dispatcher.BeginInvoke(new Action(() =>
                {
                    PostWindowState();
                })),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnRanToCompletion,
                TaskScheduler.Default);

            core.SetVirtualHostNameToFolderMapping(AppHost, WebUiAssets.Root, CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate(string.IsNullOrEmpty(DevWebUiUrl) ? $"{AppOrigin}/index.html" : DevWebUiUrl);
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            ShowFailure("界面启动失败", ex.Message);
        }
    }

    private void ConfigureCore(CoreWebView2 core)
    {
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = Debugger.IsAttached
            || string.Equals(Environment.GetEnvironmentVariable("TERMLINK_WEBUI_DEVTOOLS"), "1", StringComparison.Ordinal);
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsSwipeNavigationEnabled = false;
        core.Settings.IsPinchZoomEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;

        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.ProcessFailed += OnProcessFailed;
        core.DownloadStarting += (_, e) => e.Cancel = true;
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Uri)
            || string.Equals(e.Uri, "about:blank", StringComparison.OrdinalIgnoreCase))
            return;
        if (IsTrustedOrigin(e.Uri))
            return;

        e.Cancel = true;
        TryOpenExternal(e.Uri);
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        TryOpenExternal(e.Uri);
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        App.LogError(new InvalidOperationException($"WebView2 进程异常: {e.ProcessFailedKind} {e.Reason}"));
    }

    private static void TryOpenExternal(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
            return;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed))
            return;
        if (parsed.Scheme is not ("http" or "https" or "mailto"))
            return;
        try
        {
            Process.Start(new ProcessStartInfo(parsed.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // 打开失败忽略
        }
    }

    private void ShowFailure(string title, string detail)
    {
        _lastFailure = $"{title}: {detail}";
        FailureTitle.Text = title;
        FailureDetail.Text = detail;
        FailurePanel.Visibility = Visibility.Visible;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_restoreMaximized)
        {
            _restoreMaximized = false;
            WindowState = WindowState.Maximized;
        }
        _ = InitializeAsync();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _saveStateTimer?.Stop();
        SaveWindowState();
        if (_allowClose)
            return;

        if (!_closeConfirmed && _bridge?.IsReady == true)
        {
            int activeCount = CoreServices.Ssh.ActiveCount + CoreServices.Agent.ActiveCount;
            if (activeCount > 0)
            {
                e.Cancel = true;
                _bridge.PostEvent("window.closeRequested", new { activeCount });
                return;
            }
        }

        _allowClose = true;
        _bridge?.Dispose();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_environmentHeld)
        {
            WebView2EnvironmentFactory.Release();
            _environmentHeld = false;
        }
    }

    private void OnCopyFailure(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_lastFailure ?? FailureDetail.Text);
        }
        catch
        {
            // ignore
        }
    }

    private void OnOpenLogFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.LogDirectory}\"") { UseShellExecute = false });
        }
        catch
        {
            // ignore
        }
    }

    private void OnCloseFailureWindow(object sender, RoutedEventArgs e) => Close();
}
