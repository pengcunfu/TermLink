using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace TermLink.Core.Ssh;

/// <summary>一条 SSH 终端连接：负责跳板链、代理、认证、Shell 读写与输出流控。</summary>
internal sealed class SshConnection : IDisposable
{
    private const long HighWaterBytes = 4 * 1024 * 1024;
    private const long LowWaterBytes = 1024 * 1024;

    private readonly SshConnectionManager _manager;
    private readonly object _ackGate = new();
    private readonly CancellationTokenSource _cts = new();
    private SshChain? _chain;
    private ShellStream? _shell;
    private long _unackedBytes;
    private int _closed;
    private int _disconnectedRaised;

    public SshConnection(SshConnectionManager manager, string id, SshConnectRequest request)
    {
        _manager = manager;
        Id = id;
        Request = request;
    }

    public string Id { get; }
    public SshConnectRequest Request { get; }

    public void Start()
    {
        _ = Task.Factory.StartNew(
            ConnectCore,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    private void ConnectCore()
    {
        RaiseState("connecting", null);
        try
        {
            _chain = SshChain.Connect(_manager, Id, Request);
            _shell = _chain.Client.CreateShellStream(
                Request.TerminalType,
                (uint)Math.Max(1, Request.Cols),
                (uint)Math.Max(1, Request.Rows),
                0,
                0,
                32768);

            RaiseState("connected", null);

            if (!string.IsNullOrWhiteSpace(Request.StartupCommand))
                Write(Encoding.UTF8.GetBytes(Request.StartupCommand.Replace("\r\n", "\n") + "\n"));

            ReadLoop();
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            string message = DescribeError(ex);
            Cleanup();
            RaiseState("failed", message);
        }
        catch (Exception)
        {
            Cleanup();
            RaiseDisconnected("连接已断开");
        }
    }

    /// <summary>
    /// 为当前连接创建独立的 SFTP 通道：复用同一目标地址（含跳板转发与代理）、认证方式与主机指纹校验。
    /// </summary>
    internal SftpClient CreateSftpClient()
    {
        SshChain? chain = _chain;
        if (chain is null)
            throw new InvalidOperationException("SSH 连接尚未就绪");
        return chain.CreateSftpClient();
    }

    private void ReadLoop()
    {
        byte[] buffer = new byte[32768];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                ShellStream? shell = _shell;
                if (shell is null)
                    break;
                int read = shell.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                    break;

                byte[] chunk = buffer.AsSpan(0, read).ToArray();
                Interlocked.Add(ref _unackedBytes, read);
                _manager.RaiseData(new SshDataEvent { ConnectionId = Id, Data = chunk });
                WaitForAck();
            }
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            Cleanup();
            RaiseDisconnected(DescribeError(ex));
            return;
        }
        catch (Exception)
        {
            // 主动断开触发的异常
        }

        Cleanup();
        RaiseDisconnected(_cts.IsCancellationRequested ? "已断开连接" : "连接已被远端关闭");
    }

    private void WaitForAck()
    {
        lock (_ackGate)
        {
            while (Volatile.Read(ref _unackedBytes) > HighWaterBytes && !_cts.IsCancellationRequested)
                Monitor.Wait(_ackGate, 100);
        }
    }

    public void Acknowledge(long bytes)
    {
        long remaining = Interlocked.Add(ref _unackedBytes, -Math.Max(0, bytes));
        if (remaining < 0)
        {
            Interlocked.Exchange(ref _unackedBytes, 0);
            remaining = 0;
        }
        lock (_ackGate)
        {
            if (remaining < LowWaterBytes)
                Monitor.PulseAll(_ackGate);
        }
    }

    public void Write(byte[] data)
    {
        if (data.Length == 0)
            return;
        ShellStream? shell = _shell;
        if (shell is null)
            return;
        try
        {
            shell.Write(data, 0, data.Length);
            shell.Flush();
        }
        catch (Exception ex)
        {
            _manager.RaiseState(new SshStateEvent
            {
                ConnectionId = Id,
                SessionId = Request.SessionId,
                State = "disconnected",
                Message = "写入失败：" + ex.Message,
            });
        }
    }

    public void Resize(int cols, int rows)
    {
        ShellStream? shell = _shell;
        if (shell is null || cols <= 0 || rows <= 0)
            return;
        try
        {
            shell.ChangeWindowSize((uint)cols, (uint)rows, 0, 0);
        }
        catch
        {
            // 连接已关闭时忽略
        }
    }

    public void Disconnect()
    {
        _cts.Cancel();
        lock (_ackGate)
            Monitor.PulseAll(_ackGate);
        try
        {
            _shell?.Close();
        }
        catch
        {
            // ignore
        }
        Cleanup();
        RaiseDisconnected("已断开连接");
    }

    private void Cleanup()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1)
            return;
        try { _shell?.Dispose(); } catch { }
        _shell = null;
        SshChain? chain = _chain;
        _chain = null;
        try { chain?.Dispose(); } catch { }
    }

    private void RaiseState(string state, string? message) =>
        _manager.RaiseState(new SshStateEvent
        {
            ConnectionId = Id,
            SessionId = Request.SessionId,
            State = state,
            Message = message,
        });

    private void RaiseDisconnected(string message)
    {
        if (Interlocked.Exchange(ref _disconnectedRaised, 1) == 1)
            return;
        RaiseState("disconnected", message);
    }

    private string DescribeError(Exception ex)
    {
        return ex switch
        {
            HostKeyRejectedException => ex.Message,
            SshAuthenticationException => "认证失败：" + CleanMessage(ex.Message),
            ProxyException => "代理连接失败：" + CleanMessage(ex.Message),
            SshOperationTimeoutException => "连接超时，请检查网络与主机地址",
            TimeoutException => "连接超时，请检查网络与主机地址",
            SocketException => "网络错误：" + ex.Message,
            SshPassPhraseNullOrEmptyException => "私钥已加密，需要提供口令",
            SshConnectionException => "连接失败：" + CleanMessage(ex.Message),
            InvalidOperationException => ex.Message,
            _ => ex.Message,
        };
    }

    private static string CleanMessage(string message) =>
        string.IsNullOrWhiteSpace(message) ? "未知错误" : message.Replace("\r", " ").Replace("\n", " ").Trim();

    public void Dispose()
    {
        _cts.Cancel();
        Cleanup();
        _cts.Dispose();
    }
}
