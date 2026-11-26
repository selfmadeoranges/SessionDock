using System.Text.Json;

namespace SessionDock.Plugin;

/// <summary>
/// Stream Dock이 플러그인을 실행할 때 넘기는 인자.
/// 형식: -port 18618 -pluginUUID ... -registerEvent registerPlugin -info {json}
/// </summary>
internal sealed class LaunchArguments
{
    private const int DefaultColumns = 6;

    private readonly Dictionary<string, int> _columnsByDevice;

    private LaunchArguments(int port, string pluginUuid, string registerEvent, Dictionary<string, int> columnsByDevice)
    {
        Port = port;
        PluginUuid = pluginUuid;
        RegisterEvent = registerEvent;
        _columnsByDevice = columnsByDevice;
    }

    public int Port { get; }

    public string PluginUuid { get; }

    public string RegisterEvent { get; }

    /// <summary>
    /// 기기의 키 열 수. -info에 해당 기기가 없으면 293S의 6열로 본다.
    /// </summary>
    public int ColumnsFor(string deviceId)
    {
        if (_columnsByDevice.TryGetValue(deviceId, out int columns))
        {
            return columns;
        }

        return DefaultColumns;
    }

    public static LaunchArguments? Parse(string[] args)
    {
        string? port = null;
        string? pluginUuid = null;
        string? registerEvent = null;
        string? info = null;

        for (int i = 0; i + 1 < args.Length; i++)
        {
            switch (args[i])
            {
                case "-port":
                    port = args[i + 1];
                    break;
                case "-pluginUUID":
                    pluginUuid = args[i + 1];
                    break;
                case "-registerEvent":
                    registerEvent = args[i + 1];
                    break;
                case "-info":
                    info = args[i + 1];
                    break;
            }
        }

        if (!int.TryParse(port, out int portNumber) || pluginUuid == null || registerEvent == null)
        {
            return null;
        }

        return new LaunchArguments(portNumber, pluginUuid, registerEvent, ReadColumns(info));
    }

    private static Dictionary<string, int> ReadColumns(string? info)
    {
        var result = new Dictionary<string, int>();
        if (string.IsNullOrEmpty(info))
        {
            return result;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(info);
            if (!document.RootElement.TryGetProperty("devices", out JsonElement devices) || devices.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (JsonElement device in devices.EnumerateArray())
            {
                if (device.TryGetProperty("id", out JsonElement id)
                    && device.TryGetProperty("size", out JsonElement size)
                    && size.TryGetProperty("columns", out JsonElement columns))
                {
                    result[id.GetString() ?? ""] = columns.GetInt32();
                }
            }
        }
        catch (JsonException ex)
        {
            Log.Write("-info를 읽지 못함: " + ex.Message);
        }

        return result;
    }
}
