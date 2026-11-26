namespace SessionDock.Plugin;

/// <summary>
/// 플러그인은 Stream Dock 안에서 창 없이 돌아서, 문제를 볼 곳이 이 파일뿐이다.
/// 실행할 때마다 새로 쓴다: %LOCALAPPDATA%\SessionDock\plugin.log
/// </summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SessionDock", "plugin.log");

    private static bool _started;

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                if (!_started)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    File.WriteAllText(FilePath, "");
                    _started = true;
                }

                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
            catch (IOException)
            {
                // 로그를 못 쓰더라도 플러그인은 계속 돈다.
            }
        }
    }
}
