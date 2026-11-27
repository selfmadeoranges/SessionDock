using System.Text;
using System.Text.Json;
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
/// - 제목 색인(%USERPROFILE%\.codex\session_index.jsonl): 덧붙기만 하는 파일이라 같은 방식으로 새 줄만 읽는다.
/// 앱이 쓰고 있는 파일은 잠겨 있어서 읽기·쓰기·삭제 공유 모드로 열어야 앱을 방해하지 않고 읽힌다.
/// </summary>
internal sealed class CodexCollector
{
    private const int ReadBufferSize = 64 * 1024;

    private readonly string _sessionsFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "sessions");

    private readonly string _indexPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "session_index.jsonl");

    // 파일마다 다음에 읽을 위치(바이트). 줄바꿈으로 끝난 줄까지만 읽고, 앱이 쓰는 중인 마지막 줄은 다음에 읽는다.
    private readonly Dictionary<string, long> _offsets = new(StringComparer.OrdinalIgnoreCase);

    // 첫 사용자 메시지의 제목을 이미 전달한 파일. 이후 메시지는 모으지 않는다.
    private readonly HashSet<string> _filesWithUserTitle = new(StringComparer.OrdinalIgnoreCase);

    public CodexChanges Collect()
    {
        var changes = new CodexChanges(new List<CodexRolloutLines>(), new List<string>(), new List<string>());
        ReadRollouts(changes.Rollouts, changes.RemovedFiles);

        if (File.Exists(_indexPath))
        {
            ReadNewLines(_indexPath, changes.IndexLines, keepOnlyUseful: false);
        }

        return changes;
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
            bool? fromStart = ReadNewLines(path, lines, keepOnlyUseful: true);
            if (fromStart != null && lines.Count > 0)
            {
                rollouts.Add(new CodexRolloutLines(path, fromStart.Value, lines));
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
    private bool? ReadNewLines(string path, List<string> lines, bool keepOnlyUseful)
    {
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
