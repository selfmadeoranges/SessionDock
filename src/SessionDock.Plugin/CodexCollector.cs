using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SessionDock.Core;

namespace SessionDock.Plugin;

/// <summary>
/// 핵심 로직에 넘길 Codex 쪽 기록. 사용자 메시지는 제목에 필요한 부분만 남긴다.
/// RemovedFiles는 지난번 이후 사라진(보관, 삭제, 압축) rollout 파일 경로다.
/// </summary>
internal sealed record CodexChanges(List<CodexRolloutLines> Rollouts, List<string> IndexLines, List<string> RemovedFiles);

/// <summary>
/// Codex 쪽 파일을 이어 읽어 핵심 로직에 넘길 원본을 모은다. 파일 내용의 뜻은 핵심 로직이 해석한다.
/// - rollout 기록(%USERPROFILE%\.codex\sessions\YYYY\MM\DD\rollout-*.jsonl): 파일마다 읽은 위치(바이트)를 기억하고 새로 붙은 줄만 읽는다.
///   지난 기록 대부분은 .jsonl.zst로 압축돼 있는데 읽지 않는다. 압축본은 7일 넘게 쓰지 않은 스레드이고,
///   앱에서 그 스레드를 다시 열면 평문 .jsonl로 풀려서 여기서 읽힌다. 보관한 스레드(archived_sessions)도 읽지 않는다.
/// - 제목 색인(%USERPROFILE%\.codex\session_index.jsonl): 같은 방식으로 새 줄만 읽는다.
/// - 앱의 표시 제목 캐시(%USERPROFILE%\.codex\sqlite\codex.db): 매번 읽기 전용으로 열어 바뀐 로컬 제목을 반영한다.
///   사용자에게 허용받은 제목 캐시의 id와 표시 제목만 읽는다. 대화·턴 테이블은 조회하지 않는다.
/// 앱이 쓰고 있는 파일은 잠겨 있어서 읽기·쓰기·삭제 공유 모드로 열어야 앱을 방해하지 않고 읽힌다.
/// </summary>
internal sealed class CodexCollector
{
    private const int ReadBufferSize = 64 * 1024;

    private readonly string _sessionsFolder;

    private readonly string _indexPath;
    private readonly string _titleCachePath;

    // 캐시가 바뀔 때만 전달한다. 갱신이 늦은 같은 캐시 값이 방금 색인에 붙은 새 이름을 덮지 않게 한다.
    private Dictionary<string, string> _lastAppTitles = new();

    // 파일마다 다음에 읽을 위치(바이트). 줄바꿈으로 끝난 줄까지만 읽고, 앱이 쓰는 중인 마지막 줄은 다음에 읽는다.
    private readonly Dictionary<string, long> _offsets = new(StringComparer.OrdinalIgnoreCase);

    // 첫 사용자 메시지의 제목을 이미 전달한 파일. 이후 메시지는 모으지 않는다.
    private readonly HashSet<string> _filesWithUserTitle = new(StringComparer.OrdinalIgnoreCase);

    public CodexCollector(string? codexHome = null)
    {
        codexHome ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        _sessionsFolder = Path.Combine(codexHome, "sessions");
        _indexPath = Path.Combine(codexHome, "session_index.jsonl");
        _titleCachePath = Path.Combine(codexHome, "sqlite", "codex.db");
    }

    public CodexChanges Collect()
    {
        var changes = new CodexChanges(new List<CodexRolloutLines>(), new List<string>(), new List<string>());
        ReadRollouts(changes.Rollouts, changes.RemovedFiles);

        if (File.Exists(_indexPath))
        {
            ReadNewLines(_indexPath, changes.IndexLines, keepOnlyUseful: false, out _);
        }

        ReadAppTitles(changes.IndexLines);
        return changes;
    }

    private void ReadAppTitles(List<string> indexLines)
    {
        if (!File.Exists(_titleCachePath))
        {
            return;
        }

        var titles = new Dictionary<string, string>();
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _titleCachePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 1,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT thread_id, display_title FROM local_thread_catalog WHERE host_id = 'local'";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1))
                {
                    continue;
                }

                string id = reader.GetString(0);
                string title = reader.GetString(1);
                if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(title))
                {
                    titles[id] = title;
                }
            }
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            // 구버전의 캐시나 형식 변경, 쓰기 중 잠금은 다음에 다시 시도한다.
            // 기존 제목과 rollout 상태는 계속 쓴다. 오류에 제목이 섞이지 않도록 내용은 기록하지 않는다.
            return;
        }

        foreach ((string id, string title) in titles)
        {
            if (!_lastAppTitles.TryGetValue(id, out string? previousTitle) || previousTitle != title)
            {
                // 기존 제목 반영 경로에 두 필드만 넘긴다. 실제 값은 메모리에만 두고 파일이나 로그에 쓰지 않는다.
                indexLines.Add(JsonSerializer.Serialize(new { id, thread_name = title }));
            }
        }

        _lastAppTitles = titles;
    }

    private void ReadRollouts(List<CodexRolloutLines> rollouts, List<string> removedFiles)
    {
        if (!Directory.Exists(_sessionsFolder))
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in Directory.EnumerateFiles(_sessionsFolder, "rollout-*.jsonl", SearchOption.AllDirectories))
        {
            // 압축본(.jsonl.zst)은 읽지 않는다.
            if (!path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            seen.Add(path);
            var lines = new List<string>();
            bool? fromStart = ReadNewLines(path, lines, keepOnlyUseful: true, out long lastRecordAt);
            if (fromStart != null && (lines.Count > 0 || lastRecordAt > 0))
            {
                rollouts.Add(new CodexRolloutLines(path, fromStart.Value, lines) { LastRecordAt = lastRecordAt });
            }
        }

        // 압축되거나 보관·삭제돼서 사라진 rollout 파일은 읽은 위치를 잊고 핵심 로직에 알린다. 다시 나타나면 처음부터 읽는다.
        foreach (string path in _offsets.Keys.ToList())
        {
            if (path != _indexPath && !seen.Contains(path))
            {
                _offsets.Remove(path);
                _filesWithUserTitle.Remove(path);
                removedFiles.Add(path);
            }
        }
    }

    /// <summary>
    /// 지난번에 읽은 위치부터 파일 끝까지, 줄바꿈으로 끝난 줄을 읽어 <paramref name="lines"/>에 더한다.
    /// 파일이 지난번보다 작아졌으면 다시 쓰인 것이므로 처음부터 읽는다.
    /// </summary>
    /// <param name="keepOnlyUseful">참이면 핵심 로직이 쓰지 않는 rollout 줄은 버린다.</param>
    /// <returns>처음부터 읽었으면 참. 파일을 열지 못했으면 null이고, 읽은 위치는 그대로 둔다.</returns>
    private bool? ReadNewLines(string path, List<string> lines, bool keepOnlyUseful, out long lastRecordAt)
    {
        lastRecordAt = 0;
        _offsets.TryGetValue(path, out long offset);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, ReadBufferSize);
            if (stream.Length < offset)
            {
                offset = 0;
            }

            bool fromStart = offset == 0;
            bool hasUserTitle = !fromStart && _filesWithUserTitle.Contains(path);
            stream.Seek(offset, SeekOrigin.Begin);

            // 줄바꿈을 아직 만나지 못한 줄의 앞부분. UTF-8에서 줄바꿈 바이트는 다른 글자의 일부가 되지 않으므로 바이트로 나눠도 된다.
            var pending = new MemoryStream();
            var buffer = new byte[ReadBufferSize];
            long nextLineStart = offset;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                int start = 0;
                while (start < read)
                {
                    int newline = Array.IndexOf(buffer, (byte)'\n', start, read - start);
                    if (newline < 0)
                    {
                        pending.Write(buffer, start, read - start);
                        break;
                    }

                    pending.Write(buffer, start, newline - start);
                    nextLineStart += pending.Length + 1;
                    if (keepOnlyUseful)
                    {
                        // 본문을 버리는 도구 호출·응답·후속 메시지도 30분 기준에는 포함한다.
                        lastRecordAt = Math.Max(lastRecordAt, CodexRollout.ReadTime(pending.GetBuffer().AsSpan(0, (int)pending.Length)));
                    }

                    string line = Encoding.UTF8.GetString(pending.GetBuffer(), 0, (int)pending.Length).TrimEnd('\r');
                    pending.SetLength(0);
                    start = newline + 1;

                    if (line.Length == 0)
                    {
                        continue;
                    }

                    if (keepOnlyUseful)
                    {
                        if (!hasUserTitle)
                        {
                            string? title = CodexRollout.ReadUserTitle(line);
                            if (title != null)
                            {
                                hasUserTitle = true;
                                // 본문 전체를 목록에 담지 않고, 제목으로 쓸 부분만 같은 메시지 구조로 넘긴다.
                                lines.Add(JsonSerializer.Serialize(new
                                {
                                    type = "response_item",
                                    payload = new
                                    {
                                        type = "message",
                                        role = "user",
                                        content = new[] { new { type = "input_text", text = title } },
                                        internal_chat_message_metadata_passthrough = new
                                        {
                                            content_item_metadata = new[] { new { provenance = new { type = "user" } } },
                                        },
                                    },
                                }));
                                continue;
                            }
                        }

                        if (!CodexRollout.MayBeUseful(line))
                        {
                            continue;
                        }
                    }

                    lines.Add(line);
                }
            }

            _offsets[path] = nextLineStart;
            if (hasUserTitle)
            {
                _filesWithUserTitle.Add(path);
            }
            else
            {
                _filesWithUserTitle.Remove(path);
            }

            return fromStart;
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
