using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RipClipShip.Capture;

internal sealed class ObsSocket : IDisposable
{
    private readonly ClientWebSocket _socket = new();
    private int _nextId;

    public async Task ConnectAsync(int port, string password, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        await _socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), timeout.Token).ConfigureAwait(false);
        var hello = await ReceiveAsync(timeout.Token).ConfigureAwait(false);
        if (hello.GetProperty("op").GetInt32() != 0)
            throw new InvalidOperationException("OBS did not start its local control channel.");

        var identify = new Dictionary<string, object?> { ["rpcVersion"] = 1, ["eventSubscriptions"] = 0 };
        if (hello.GetProperty("d").TryGetProperty("authentication", out var auth))
        {
            var secret = Sha(password + auth.GetProperty("salt").GetString());
            identify["authentication"] = Sha(secret + auth.GetProperty("challenge").GetString());
        }

        await SendAsync(1, identify, timeout.Token).ConfigureAwait(false);
        var identified = await ReceiveAsync(timeout.Token).ConfigureAwait(false);
        if (identified.GetProperty("op").GetInt32() != 2)
            throw new InvalidOperationException("OBS rejected the local control channel.");
    }

    public async Task<JsonElement> RequestAsync(string type, CancellationToken cancel, object? data = null)
    {
        var id = Interlocked.Increment(ref _nextId).ToString();
        var payload = new Dictionary<string, object?> { ["requestType"] = type, ["requestId"] = id };
        if (data != null)
            payload["requestData"] = data;
        await SendAsync(6, payload, cancel).ConfigureAwait(false);
        while (true)
        {
            var message = await ReceiveAsync(cancel).ConfigureAwait(false);
            if (message.GetProperty("op").GetInt32() != 7)
                continue;
            var body = message.GetProperty("d");
            if (body.GetProperty("requestId").GetString() != id)
                continue;
            var status = body.GetProperty("requestStatus");
            if (!status.GetProperty("result").GetBoolean())
            {
                var comment = status.TryGetProperty("comment", out var text) ? text.GetString() : null;
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(comment) ? "OBS could not " + type + "." : comment);
            }
            return body.TryGetProperty("responseData", out var response) ? response.Clone() : default;
        }
    }

    public void Dispose()
    {
        try { _socket.Abort(); }
        catch (ObjectDisposedException) { }
        _socket.Dispose();
    }

    private async Task SendAsync(int op, object data, CancellationToken cancel)
    {
        var json = JsonSerializer.Serialize(new { op, d = data });
        var bytes = Encoding.UTF8.GetBytes(json);
        await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancel).ConfigureAwait(false);
    }

    private async Task<JsonElement> ReceiveAsync(CancellationToken cancel)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var read = await _socket.ReceiveAsync(buffer, cancel).ConfigureAwait(false);
            if (read.MessageType == WebSocketMessageType.Close)
                throw new IOException("OBS closed the local control channel.");
            message.Write(buffer, 0, read.Count);
            if (read.EndOfMessage)
                break;
        }

        using var doc = JsonDocument.Parse(message.ToArray());
        return doc.RootElement.Clone();
    }

    private static string Sha(string value) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
