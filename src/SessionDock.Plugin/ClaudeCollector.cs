using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SessionDock.Core;

namespace SessionDock.Plugin;

/// <summary>
/// Claude 쪽 파일을 읽어 핵심 로직에 넘길 원본을 모은다. 파일 내용의 뜻은 핵심 로직이 해석한다.
/// - 세션 프로세스 파일(%USERPROFILE%\.claude\sessions\&lt;pid&gt;.json): 매번 전부 읽고, 프로세스가 살아 있는 것만 넘긴다.
/// - Code 탭 메타데이터(local_&lt;uuid&gt;.json): 수가 많고 합치면 수 MB라서 바뀐 파일만 읽는다.
/// - hook 이벤트(%LOCALAPPDATA%\SessionDock\claude-hook-events.jsonl): 지난번 이후 덧붙은 줄만 읽는다.
/// </summary>
internal sealed class ClaudeCollector
{
    // 플러그인이 시작될 때 이벤트 파일이 이보다 크면 지운다. 한 줄이 100바이트 남짓이라 수만 개 이벤트에 해당한다.
    private const long HookEventsFileLimit = 4 * 1024 * 1024;

    private readonly string _hookEventsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SessionDock", "claude-hook-events.jsonl");

    // 다음에 읽을 위치. -1이면 아직 한 번도 읽지 않았다.
    private long _hookEventsOffset = -1;

    private readonly string _processFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "sessions");

    private readonly string _claudeDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");

    private readonly Dictionary<string, DateTime> _metadataWriteTimes = new(StringComparer.OrdinalIgnoreCase);

    public ClaudeRecordBatch Collect(long now)
    {
        var liveProcessFiles = new List<string>();
        var changedMetadataFiles = new List<string>();
        var removedMetadataSessionIds = new List<string>();

        // 프로세스 상태를 먼저 읽고 hook 이벤트를 나중에 읽는다. 그래야 status보다 앞서 일어난 이벤트를 같은 묶음에 담는다.
        ReadLiveProcesses(liveProcessFiles);
        ReadMetadataChanges(changedMetadataFiles, removedMetadataSessionIds);
        List<string> hookEvents = ReadNewHookEvents();

        return new ClaudeRecordBatch
        {
            Now = now,
            HookEvents = hookEvents,
            LiveProcessFiles = liveProcessFiles,
            ChangedMetadataFiles = changedMetadataFiles,
            RemovedMetadataSessionIds = removedMetadataSessionIds,
        };
    }

    /// <summary>
    /// 지난번 이후 덧붙은 완성된 줄만 돌려준다. 기록기가 쓰는 중이라 줄바꿈이 없는 마지막 줄은 다음에 읽는다.
    /// 처음 읽을 때는 그동안 쌓인 이벤트를 건너뛴다. 플러그인이 꺼져 있던 동안의 완료는 보여주지 않기 때문이다.
    /// </summary>
    private List<string> ReadNewHookEvents()
    {
        var lines = new List<string>();
        if (!File.Exists(_hookEventsPath))
        {
            _hookEventsOffset = 0;
            return lines;
        }

        if (_hookEventsOffset < 0 && new FileInfo(_hookEventsPath).Length > HookEventsFileLimit)
        {
            TryDelete(_hookEventsPath);
            _hookEventsOffset = 0;
            return lines;
        }

        using var stream = new FileStream(_hookEventsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (_hookEventsOffset < 0)
        {
            _hookEventsOffset = stream.Length;
            return lines;
        }

        if (_hookEventsOffset > stream.Length)
        {
            // 파일이 지워졌다가 새로 생겼다.
            _hookEventsOffset = 0;
        }

        long unread = stream.Length - _hookEventsOffset;
        if (unread <= 0)
        {
            return lines;
        }

        var buffer = new byte[unread];
        stream.Seek(_hookEventsOffset, SeekOrigin.Begin);
        int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (read == 0)
        {
            return lines;
        }

        int lastNewline = Array.LastIndexOf(buffer, (byte)'\n', read - 1);
        if (lastNewline < 0)
        {
            return lines;
        }

        _hookEventsOffset += lastNewline + 1;
        string text = Encoding.UTF8.GetString(buffer, 0, lastNewline + 1);
        foreach (string line in text.Split('\n'))
        {
            if (line.Trim().Length > 0)
            {
                lines.Add(line);
            }
        }

        return lines;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // 기록기가 쓰는 중이면 다음 시작 때 다시 지운다.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void ReadLiveProcesses(List<string> files)
    {
        if (!Directory.Exists(_processFolder))
        {
            return;
        }

        foreach (string path in Directory.EnumerateFiles(_processFolder, "*.json"))
        {
            string? text = TryReadAllText(path);
            if (text != null && IsProcessAlive(text))
            {
                files.Add(text);
            }
        }
    }

    /// <summary>
    /// 파일의 pid가 살아 있고, 그 프로세스의 시작 시각이 파일의 procStart(FILETIME)와 같아야 같은 프로세스다.
    /// 앱이 비정상 종료돼서 남은 파일이나, 다른 프로그램이 그 PID를 다시 쓰는 경우를 걸러낸다.
    /// </summary>
    private static bool IsProcessAlive(string text)
    {
        int pid;
        long procStart = 0;
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("pid", out JsonElement pidElement)
                || !pidElement.TryGetInt32(out pid))
            {
                return false;
            }

            if (root.TryGetProperty("procStart", out JsonElement startElement) && startElement.ValueKind == JsonValueKind.String)
            {
                long.TryParse(startElement.GetString(), out procStart);
            }
        }
        catch (JsonException)
        {
            return false;
        }

        try
        {
            using Process process = Process.GetProcessById(pid);
            if (procStart == 0)
            {
                return true;
            }

            return process.StartTime.ToFileTimeUtc() == procStart;
        }
        catch (ArgumentException)
        {
            // 그 PID의 프로세스가 없다.
            return false;
        }
        catch (InvalidOperationException)
        {
            // 확인하는 사이에 끝났다.
            return false;
        }
        catch (Win32Exception)
        {
            // 시작 시각을 읽을 권한이 없으면 살아 있다고 본다.
            return true;
        }
    }

    private void ReadMetadataChanges(List<string> changed, List<string> removed)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in MetadataFolders())
        {
            foreach (string path in Directory.EnumerateFiles(folder, "local_*.json"))
            {
                seen.Add(path);
                DateTime writeTime = File.GetLastWriteTimeUtc(path);
                if (_metadataWriteTimes.TryGetValue(path, out DateTime known) && known == writeTime)
                {
                    continue;
                }

                string? text = TryReadAllText(path);

                // 앱이 쓰는 도중에 읽어서 끝이 잘린 파일은 기록해 두지 않고 다음에 다시 읽는다.
                if (text == null || !text.TrimEnd().EndsWith('}'))
                {
                    continue;
                }

                _metadataWriteTimes[path] = writeTime;
                changed.Add(text);
            }
        }

        foreach (string path in _metadataWriteTimes.Keys.ToList())
        {
            if (seen.Contains(path))
            {
                continue;
            }

            _metadataWriteTimes.Remove(path);

            // 파일 이름이 곧 세션 id다: local_<uuid>.json
            removed.Add(Path.GetFileNameWithoutExtension(path));
        }
    }

    /// <summary>
    /// %LOCALAPPDATA%\Claude-Data\claude_*\claude-code-sessions\&lt;account&gt;\&lt;org&gt;
    /// </summary>
    private IEnumerable<string> MetadataFolders()
    {
        if (!Directory.Exists(_claudeDataFolder))
        {
            yield break;
        }

        foreach (string appFolder in Directory.EnumerateDirectories(_claudeDataFolder, "claude_*"))
        {
            string sessionsFolder = Path.Combine(appFolder, "claude-code-sessions");
            if (!Directory.Exists(sessionsFolder))
            {
                continue;
            }

            foreach (string accountFolder in Directory.EnumerateDirectories(sessionsFolder))
            {
                foreach (string orgFolder in Directory.EnumerateDirectories(accountFolder))
                {
                    yield return orgFolder;
                }
            }
        }
    }

    private static string? TryReadAllText(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
