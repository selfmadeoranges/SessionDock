using SessionDock.Plugin;

// 기기 없이 키 모습을 확인할 때 쓴다: SessionDock.Plugin.exe --render-samples <폴더>
if (args.Length == 2 && args[0] == "--render-samples")
{
    Directory.CreateDirectory(args[1]);
    var renderer = new KeyRenderer();
    for (int slot = 1; slot <= 4; slot++)
    {
        byte[] png = renderer.Render(ExampleSessions.For(slot));
        File.WriteAllBytes(Path.Combine(args[1], $"slot{slot}.png"), png);
    }

    return 0;
}

LaunchArguments? launch = LaunchArguments.Parse(args);
if (launch == null)
{
    Log.Write("실행 인자가 올바르지 않음: " + string.Join(' ', args));
    return 1;
}

Log.Write($"시작: port={launch.Port}, uuid={launch.PluginUuid}");

try
{
    var connection = new StreamDockConnection(launch);
    await connection.RunAsync(CancellationToken.None);
}
catch (Exception ex)
{
    Log.Write("연결이 끊김: " + ex);
    return 1;
}

Log.Write("종료");
return 0;
