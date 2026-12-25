using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TermLink.Core.Agent;

/// <summary>
/// 本地命名管道服务：接收 termlink-remote 辅助脚本的请求并转交处理函数。
/// 协议为 4 字节小端长度前缀 + UTF-8 JSON 帧；仅允许当前用户连接（PipeOptions.CurrentUserOnly）。
/// </summary>
internal sealed class AgentBridgeServer : IDisposable
{
    private const int MaxRequestBytes = 4 * 1024 * 1024;
    private const int MaxResponseBytes = 32 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Func<AgentPipeRequest, Task<AgentPipeResponse>> _handler;
    private readonly CancellationTokenSource _cts = new();
    private Task? _listenTask;
    private int _disposed;

    public AgentBridgeServer(string pipeName, Func<AgentPipeRequest, Task<AgentPipeResponse>> handler)
    {
        PipeName = pipeName;
        _handler = handler;
    }

    public string PipeName { get; }

    public void Start()
    {
        if (_listenTask is not null)
            return;
        _listenTask = Task.Run(ListenLoop);
    }

    private async Task ListenLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                NamedPipeServerStream connected = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connected));
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException) when (_cts.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // 管道实例异常：稍后重试，避免忙等
                try { await Task.Delay(200, _cts.Token).ConfigureAwait(false); } catch { break; }
            }
            finally
            {
                server?.Dispose();
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream server)
    {
        AgentPipeResponse response;
        try
        {
            byte[]? payload = await ReadFrameAsync(server, MaxRequestBytes, _cts.Token).ConfigureAwait(false);
            AgentPipeRequest? request = payload is null
                ? null
                : JsonSerializer.Deserialize<AgentPipeRequest>(payload, JsonOptions);
            if (request is null)
            {
                response = AgentPipeResponse.Fail("请求格式无效");
            }
            else
            {
                try
                {
                    response = await _handler(request).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    response = AgentPipeResponse.Fail(ex.Message);
                }
            }
        }
        catch (Exception ex)
        {
            response = AgentPipeResponse.Fail(ex.Message);
        }

        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(response, JsonOptions);
            if (bytes.Length > MaxResponseBytes)
            {
                bytes = JsonSerializer.SerializeToUtf8Bytes(
                    AgentPipeResponse.Fail("响应内容过大"), JsonOptions);
            }
            await WriteFrameAsync(server, bytes, _cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // 客户端提前断开时忽略
        }
        finally
        {
            try { server.Dispose(); } catch { }
        }
    }

    internal static async Task<byte[]?> ReadFrameAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        byte[] lengthBuffer = new byte[4];
        if (!await ReadExactAsync(stream, lengthBuffer, ct).ConfigureAwait(false))
            return null;
        int length = BinaryPrimitives.ReadInt32LittleEndian(lengthBuffer);
        if (length <= 0 || length > maxBytes)
            throw new InvalidDataException("请求长度无效");
        byte[] payload = new byte[length];
        if (!await ReadExactAsync(stream, payload, ct).ConfigureAwait(false))
            throw new EndOfStreamException("请求数据不完整");
        return payload;
    }

    internal static async Task WriteFrameAsync(Stream stream, byte[] payload, CancellationToken ct)
    {
        byte[] lengthBuffer = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lengthBuffer, payload.Length);
        await stream.WriteAsync(lengthBuffer, ct).ConfigureAwait(false);
        await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read <= 0)
            {
                if (offset == 0)
                    return false;
                throw new EndOfStreamException("数据流意外结束");
            }
            offset += read;
        }
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        try { _cts.Cancel(); } catch { }
        try { _listenTask?.Wait(500); } catch { }
        _cts.Dispose();
    }
}
