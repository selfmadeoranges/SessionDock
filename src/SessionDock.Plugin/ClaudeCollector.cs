using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace SessionDock.Plugin;

/// <summary>
/// 핵심 로직에 넘길 Claude 쪽 원본.
/// </summary>
internal sealed record ClaudeChanges(
    List<string> LiveProcessFiles,
    List<string> ChangedMetadataFiles,
    List<string> RemovedMetadataSessionIds);

/// <summary>
/// Claude 쪽 파일을 읽어 핵심 로직에 넘길 원본을 모은다. 파일 내용의 뜻은 핵심 로직이 해석한다.
/// - 세션 프로세스 파일(%USERPROFILE%\.claude\sessions\&lt;pid&gt;.json): 매번 전부 읽고, 프로세스가 살아 있는 것만 넘긴다.
/// - Code 탭 메타데이터(local_&lt;uuid&gt;.json): 수가 많고 합치면 수 MB라서 바뀐 파일만 읽는다.
/// </summary>
internal sealed class ClaudeCollector
{
    private readonly string _processFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "sessions");

    private readonly string _claudeDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");

    private readonly Dictionary<string, DateTime> _metadataWriteTimes = new(StringComparer.OrdinalIgnoreCase);

    public ClaudeChanges Collect()
    {
        var changes = new ClaudeChanges(new List<string>(), new List<string>(), new List<string>());
        ReadLiveProcesses(changes.LiveProcessFiles);
        ReadMetadataChanges(changes.ChangedMetadataFiles, changes.RemovedMetadataSessionIds);
        return changes;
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
