using SessionDock.Plugin;

// 기기 없이 키 모습을 확인할 때 쓴다: SessionDock.Plugin.exe --render-samples <폴더>
if (args.Length == 2 && args[0] == "--render-samples")
{
    Directory.CreateDirectory(args[1]);
    var renderer = new KeyRenderer();
    foreach ((string name, var view, bool lit) in ExampleSessions.All())
    {
        File.WriteAllBytes(Path.Combine(args[1], name + ".png"), renderer.Render(view, lit));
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

var controller = new DockController();
var connection = new StreamDockConnection(launch, controller);
using var stop = new CancellationTokenSource();

try
{
    await connection.ConnectAsync(stop.Token);

    // Stream Dock이 연결을 닫거나 컨트롤러가 멈추면 둘 다 끝낸다.
    Task receiving = connection.ReceiveLoopAsync(stop.Token);
    Task controlling = controller.RunAsync(connection, stop.Token);
    Task first = await Task.WhenAny(receiving, controlling);
    stop.Cancel();
    await first;
}
catch (OperationCanceledException)
{
    // 끝낼 때 취소한 것이다.
}
catch (Exception ex)
{
    Log.Write("연결이 끊김: " + ex);
    return 1;
}

Log.Write("종료");
return 0;
