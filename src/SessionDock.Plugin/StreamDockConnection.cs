using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using SessionDock.Core;

namespace SessionDock.Plugin;

/// <summary>
/// Stream Dock과 주고받는 WebSocket 연결. Elgato 방식 프로토콜(SDKVersion 1)을 쓴다.
/// </summary>
internal sealed class StreamDockConnection
{
    private readonly LaunchArguments _launch;
    private readonly ClientWebSocket _socket = new();
    private readonly KeyRenderer _renderer = new();

    public StreamDockConnection(LaunchArguments launch)
    {
        _launch = launch;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await _socket.ConnectAsync(new Uri($"ws://127.0.0.1:{_launch.Port}"), cancellationToken);
        await SendAsync(new { @event = _launch.RegisterEvent, uuid = _launch.PluginUuid }, cancellationToken);
        Log.Write("등록 보냄");

        while (_socket.State == WebSocketState.Open)
        {
            string? message = await ReceiveAsync(cancellationToken);
            if (message == null)
            {
                break;
            }

            try
            {
                await HandleAsync(message, cancellationToken);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                Log.Write("메시지를 처리하지 못함: " + ex.Message);
            }
        }
    }

    private async Task HandleAsync(string message, CancellationToken cancellationToken)
    {
        using JsonDocument document = JsonDocument.Parse(message);
        JsonElement root = document.RootElement;
        string eventName = root.TryGetProperty("event", out JsonElement eventElement) ? eventElement.GetString() ?? "" : "";

        if (eventName != "willAppear")
        {
            return;
        }

        string context = root.GetProperty("context").GetString() ?? "";
        string device = root.TryGetProperty("device", out JsonElement deviceElement) ? deviceElement.GetString() ?? "" : "";
        int slotNumber = ReadSlotNumber(root.GetProperty("payload"), device);

        SlotView view = ExampleSessions.For(slotNumber);
        byte[] png = _renderer.Render(view);
        await SetImageAsync(context, png, cancellationToken);
        Log.Write($"키를 그림: 칸 {slotNumber}");
    }

    /// <summary>
    /// 01 티켓에서는 키 좌표를 행 우선으로 센 번호를 칸 번호로 쓴다.
    /// 세션 키를 놓은 키만 세는 규칙은 02 티켓에서 핵심 로직으로 옮긴다.
    /// </summary>
    private int ReadSlotNumber(JsonElement payload, string device)
    {
        if (!payload.TryGetProperty("coordinates", out JsonElement coordinates))
        {
            return 1;
        }

        int column = coordinates.GetProperty("column").GetInt32();
        int row = coordinates.GetProperty("row").GetInt32();
        return row * _launch.ColumnsFor(device) + column + 1;
    }

    private Task SetImageAsync(string context, byte[] png, CancellationToken cancellationToken)
    {
        var message = new
        {
            @event = "setImage",
            context,
            payload = new
            {
                image = "data:image/png;base64," + Convert.ToBase64String(png),
                target = 0
            }
        };
        return SendAsync(message, cancellationToken);
    }

    private async Task SendAsync(object message, CancellationToken cancellationToken)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        await _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cancellationToken);
    }

    private async Task<string?> ReceiveAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        using var stream = new MemoryStream();

        while (true)
        {
            WebSocketReceiveResult result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                Log.Write("Stream Dock이 연결을 닫음");
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", cancellationToken);
                return null;
            }

            stream.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
            }
        }
    }
}
