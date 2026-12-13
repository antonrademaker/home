using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HomeEnergyDashboard.Infrastructure.Data;

public interface IHomeAssistantWebSocketConnector
{
    Task<WebSocket> ConnectAsync(Uri uri, CancellationToken cancellationToken);
}

public sealed class ClientWebSocketConnector : IHomeAssistantWebSocketConnector
{
    public async Task<WebSocket> ConnectAsync(Uri uri, CancellationToken cancellationToken)
    {
        var socket = new ClientWebSocket();
        try
        {
            await socket.ConnectAsync(uri, cancellationToken);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

// Read commands that HA authorizes for read-only users, unlike the equivalent REST actions.
internal static class HomeAssistantWebSocket
{
    private const int MaxMessageBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static Task<JsonElement> ExecuteAsync(
        IHomeAssistantWebSocketConnector connector,
        Uri baseUri,
        string token,
        HomeAssistantOperation operation,
        JsonObject command,
        bool waitForEvent,
        CancellationToken cancellationToken,
        EnergyTelemetry? telemetry)
    {
        var builder = new UriBuilder(new Uri(baseUri, "api/websocket"))
        {
            Scheme = baseUri.Scheme == Uri.UriSchemeHttps ? "wss" : "ws"
        };
        var uri = builder.Uri;
        return telemetry is null
            ? ExecuteCommandAsync(connector, uri, token, command, waitForEvent, cancellationToken)
            : telemetry.ReadUpstreamAsync(operation, uri, null,
                () => ExecuteCommandAsync(connector, uri, token, command, waitForEvent, cancellationToken), cancellationToken);
    }

    private static async Task<JsonElement> ExecuteCommandAsync(IHomeAssistantWebSocketConnector connector, Uri uri,
        string token, JsonObject command, bool waitForEvent, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        var ct = timeout.Token;
        try
        {
            using var socket = await connector.ConnectAsync(uri, ct);
            await ExpectTypeAsync(socket, "auth_required", ct);
            await SendAsync(socket, new JsonObject { ["type"] = "auth", ["access_token"] = token }, ct);
            var auth = await ReceiveAsync(socket, ct);
            if (TypeOf(auth) != "auth_ok")
            {
                throw new EnergyDataUnavailableException("home-assistant-websocket-auth-failed");
            }

            command["id"] = 1;
            await SendAsync(socket, command, ct);
            while (true)
            {
                var message = await ReceiveAsync(socket, ct);
                if (!message.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || id.GetInt32() != 1)
                {
                    continue;
                }

                switch (TypeOf(message))
                {
                    case "result" when !message.TryGetProperty("success", out var success) || !success.GetBoolean():
                        throw new EnergyDataUnavailableException("home-assistant-websocket-command-failed");
                    case "result" when !waitForEvent:
                        return message.TryGetProperty("result", out var result)
                            ? result.Clone()
                            : throw new EnergyDataUnavailableException("invalid-home-assistant-websocket-payload");
                    case "event" when waitForEvent:
                        await CloseQuietlyAsync(socket);
                        return message.TryGetProperty("event", out var payload)
                            ? payload.Clone()
                            : throw new EnergyDataUnavailableException("invalid-home-assistant-websocket-payload");
                }
            }
        }
        catch (WebSocketException)
        {
            throw new EnergyDataUnavailableException("home-assistant-websocket-unavailable");
        }
        catch (IOException)
        {
            throw new EnergyDataUnavailableException("home-assistant-websocket-unavailable");
        }
        catch (JsonException)
        {
            throw new EnergyDataUnavailableException("invalid-home-assistant-websocket-payload");
        }
        catch (InvalidOperationException)
        {
            throw new EnergyDataUnavailableException("invalid-home-assistant-websocket-payload");
        }
    }

    private static async Task ExpectTypeAsync(WebSocket socket, string type, CancellationToken ct)
    {
        if (TypeOf(await ReceiveAsync(socket, ct)) != type)
        {
            throw new EnergyDataUnavailableException("invalid-home-assistant-websocket-payload");
        }
    }

    private static string? TypeOf(JsonElement message) =>
        message.ValueKind == JsonValueKind.Object && message.TryGetProperty("type", out var type) &&
        type.ValueKind == JsonValueKind.String ? type.GetString() : null;

    private static Task SendAsync(WebSocket socket, JsonObject message, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, ct);

    private static async Task<JsonElement> ReceiveAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new ArrayBufferWriter<byte>();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.GetMemory(16 * 1024), ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new EnergyDataUnavailableException("home-assistant-websocket-closed");
            }

            buffer.Advance(result.Count);
            if (buffer.WrittenCount > MaxMessageBytes)
            {
                throw new EnergyDataUnavailableException("home-assistant-websocket-message-too-large");
            }

            if (result.EndOfMessage)
            {
                using var document = JsonDocument.Parse(buffer.WrittenMemory);
                return document.RootElement.Clone();
            }
        }
    }

    private static async Task CloseQuietlyAsync(WebSocket socket)
    {
        try
        {
            using var close = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, close.Token);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or IOException)
        {
        }
    }
}
