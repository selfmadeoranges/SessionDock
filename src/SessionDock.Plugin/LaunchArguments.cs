namespace SessionDock.Plugin;

/// <summary>
/// Stream Dock이 플러그인을 실행할 때 넘기는 인자.
/// 형식: -port 18618 -pluginUUID ... -registerEvent registerPlugin -info {json}
/// </summary>
internal sealed class LaunchArguments
{
    private LaunchArguments(int port, string pluginUuid, string registerEvent)
    {
        Port = port;
        PluginUuid = pluginUuid;
        RegisterEvent = registerEvent;
    }

    public int Port { get; }

    public string PluginUuid { get; }

    public string RegisterEvent { get; }

    public static LaunchArguments? Parse(string[] args)
    {
        string? port = null;
        string? pluginUuid = null;
        string? registerEvent = null;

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
            }
        }

        if (!int.TryParse(port, out int portNumber) || pluginUuid == null || registerEvent == null)
        {
            return null;
        }

        return new LaunchArguments(portNumber, pluginUuid, registerEvent);
    }
}
