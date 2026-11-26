using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace SessionDock.Plugin;

/// <summary>
/// Stream Dock과 주고받는 WebSocket 연결. Elgato 방식 프로토콜(SDKVersion 1)을 쓴다.
/// 받은 키 이벤트는 컨트롤러에 넘기고, 키 이미지는 컨트롤러가 보낸다.
/// </summary>
internal sealed class StreamDockConnection
{
    private readonly LaunchArguments _launch;
    private readonly DockController _controller;
    private readonly ClientWebSocket _socket = new();

    // 이미지 전송(컨트롤러)과 닫기 응답(받기 루프)이 겹치지 않게 한다.
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    public StreamDockConnection(LaunchArguments launch, DockController controller)
    {
        _launch = launch;
        _controller = controller;
    }

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await _socket.ConnectAsync(new Uri($"ws://127.0.0.1:{_launch.Port}"), cancellationToken);
        await SendAsync(new { @event = _launch.RegisterEvent, uuid = _launch.PluginUuid }, cancellationToken);
        Log.Write("등록 보냄");
    }

    /// <summary>
    /// Stream Dock이 연결을 닫을 때까지 메시지를 받는다.
    /// </summary>
    public async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        while (_socket.State == WebSocketState.Open)
        {
            string? message = await ReceiveAsync(cancellationToken);
            if (message == null)
            {
                break;
            }

            try
            {
                Handle(message);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                Log.Write("메시지를 처리하지 못함: " + ex.Message);
            }
        }
    }

    public Task SetImageAsync(string context, byte[] png, CancellationToken cancellationToken)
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

    private void Handle(string message)
    {
        using JsonDocument document = JsonDocument.Parse(message);
        JsonElement root = document.RootElement;
        string eventName = root.TryGetProperty("event", out JsonElement eventElement) ? eventElement.GetString() ?? "" : "";
        string context = root.TryGetProperty("context", out JsonElement contextElement) ? contextElement.GetString() ?? "" : "";

        switch (eventName)
        {
            case "willAppear":
                if (TryReadPosition(root, out KeyPosition position))
                {
                    _controller.KeyAppeared(context, position);
                }

                break;
            case "willDisappear":
                _controller.KeyDisappeared(context);
                break;
            case "keyDown":
                _controller.KeyPressed(context);
                break;
        }
    }

    private static bool TryReadPosition(JsonElement root, out KeyPosition position)
    {
        position = default;
        if (!root.TryGetProperty("payload", out JsonElement payload)
            || !payload.TryGetProperty("coordinates", out JsonElement coordinates))
        {
            return false;
        }

        int column = coordinates.GetProperty("column").GetInt32();
        int row = coordinates.GetProperty("row").GetInt32();
        position = new KeyPosition(row, column);
        return true;
    }

    private async Task SendAsync(object message, CancellationToken cancellationToken)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            await _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cancellationToken);
        }
        finally
        {
            _sendLock.Release();
        }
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
                await _sendLock.WaitAsync(cancellationToken);
                try
                {
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", cancellationToken);
                }
                finally
                {
                    _sendLock.Release();
                }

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
