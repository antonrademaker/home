using System.IO.Pipelines;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using HomeEnergyDashboard.Infrastructure.Data;

namespace HomeEnergyDashboard.Tests;

// In-memory Home Assistant websocket server using real websocket framing over pipes.
public sealed class FakeHomeAssistantWebSocket(string token, Func<JsonElement, object[]> respond)
    : IHomeAssistantWebSocketConnector
{
    public Uri? LastUri { get; private set; }

    public Task<WebSocket> ConnectAsync(Uri uri, CancellationToken cancellationToken)
    {
        LastUri = uri;
        var toServer = new Pipe();
        var toClient = new Pipe();
        var server = WebSocket.CreateFromStream(
            new DuplexStream(toServer.Reader.AsStream(), toClient.Writer.AsStream()), true, null, Timeout.InfiniteTimeSpan);
        var client = WebSocket.CreateFromStream(
            new DuplexStream(toClient.Reader.AsStream(), toServer.Writer.AsStream()), false, null, Timeout.InfiniteTimeSpan);
        _ = Task.Run(() => ServeAsync(server));
        return Task.FromResult(client);
    }

    private async Task ServeAsync(WebSocket server)
    {
        using (server)
        {
            await SendAsync(server, new { type = "auth_required" });
            using var auth = await ReceiveAsync(server);
            if (auth.RootElement.GetProperty("type").GetString() != "auth" ||
                auth.RootElement.GetProperty("access_token").GetString() != token)
            {
                await SendAsync(server, new { type = "auth_invalid" });
                return;
            }

            await SendAsync(server, new { type = "auth_ok" });
            using var command = await ReceiveAsync(server);
            foreach (var message in respond(command.RootElement))
            {
                await SendAsync(server, message);
            }
        }
    }

    private static Task SendAsync(WebSocket socket, object message) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<JsonDocument> ReceiveAsync(WebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
        return JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, result.Count));
    }

    private sealed class DuplexStream(Stream read, Stream write) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => write.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => write.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => read.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            read.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            read.ReadAsync(buffer, offset, count, cancellationToken);
        public override void Write(byte[] buffer, int offset, int count) => write.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            write.WriteAsync(buffer, cancellationToken);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            write.WriteAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                read.Dispose();
                write.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
