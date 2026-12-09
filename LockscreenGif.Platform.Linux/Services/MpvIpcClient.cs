using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LockscreenGif.Platform.Linux.Services;

public sealed class MpvIpcClient
{
    private readonly string _socketPath;
    private readonly TimeSpan _defaultTimeout;
    private int _nextRequestId = 1;

    public MpvIpcClient(string socketPath, TimeSpan? defaultTimeout = null)
    {
        _socketPath = socketPath;
        _defaultTimeout = defaultTimeout ?? TimeSpan.FromSeconds(2);
    }

    public Task PauseAsync(CancellationToken cancellationToken = default) =>
        SendCommandAsync(["set_property", "pause", true], cancellationToken);

    public Task ResumeAsync(CancellationToken cancellationToken = default) =>
        SendCommandAsync(["set_property", "pause", false], cancellationToken);

    public Task QuitAsync(CancellationToken cancellationToken = default) => SendCommandAsync(["quit"], cancellationToken);

    public async Task<string?> GetHwdecCurrentAsync(CancellationToken cancellationToken = default)
    {
        var data = await SendCommandAsync(["get_property", "hwdec-current"], cancellationToken).ConfigureAwait(false);
        return data.HasValue && data.Value.ValueKind == JsonValueKind.String ? data.Value.GetString() : null;
    }

    public async Task<JsonElement?> SendCommandAsync(object[] command, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_defaultTimeout);

        var requestId = Interlocked.Increment(ref _nextRequestId);
        var payload = JsonSerializer.Serialize(new { command, request_id = requestId }) + "\n";

        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), cts.Token).ConfigureAwait(false);

        using var stream = new NetworkStream(socket, ownsSocket: false);
        var bytes = Encoding.UTF8.GetBytes(payload);
        await stream.WriteAsync(bytes, cts.Token).ConfigureAwait(false);
        await stream.FlushAsync(cts.Token).ConfigureAwait(false);

        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        while (true)
        {
            var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
            if (line == null)
            {
                return null;
            }

            using var doc = JsonDocument.Parse(line);
            if (
                doc.RootElement.TryGetProperty("request_id", out var respId)
                && respId.ValueKind == JsonValueKind.Number
                && respId.GetInt32() == requestId
            )
            {
                if (doc.RootElement.TryGetProperty("error", out var err) && err.GetString() is string errStr && errStr != "success")
                {
                    throw new InvalidOperationException($"mpv IPC error: {errStr}");
                }

                return doc.RootElement.TryGetProperty("data", out var data) ? data.Clone() : null;
            }
        }
    }
}
