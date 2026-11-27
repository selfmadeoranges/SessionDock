using System.Globalization;
using System.Text.Json;

namespace SessionDock.Core;

/// <summary>
/// 수집기가 Codex rollout 기록 파일(%USERPROFILE%\.codex\sessions\YYYY\MM\DD\rollout-*.jsonl) 하나에서
/// 지난번 이후 새로 읽은 줄들. 한 파일의 줄은 모두 그 파일 첫 줄(session_meta)이 가리키는 스레드의 기록이다.
/// </summary>
/// <param name="FilePath">rollout 파일 경로. 같은 파일에서 읽은 줄을 묶는 데만 쓴다.</param>
/// <param name="FromStart">파일 처음부터 읽은 줄인지. 처음부터 읽은 줄은 첫 줄이 session_meta이고, 파일이 생긴 뒤로 쌓인 지난 기록이다.</param>
/// <param name="Lines">새로 읽은 줄. 줄바꿈으로 끝난 줄만 넣고, 사용자 메시지는 제목에 필요한 부분만 남긴다.</param>
public sealed record CodexRolloutLines(string FilePath, bool FromStart, IReadOnlyList<string> Lines)
{
    /// <summary>
    /// 이번에 읽은 모든 줄의 마지막 기록 시각(밀리초). 본문을 버린 줄도 포함하며, 0이면 Lines에서 구한다.
    /// </summary>
    public long LastRecordAt { get; init; }
}

/// <summary>
/// Codex rollout 기록에서 핵심 로직이 읽는 줄을 고른다.
/// </summary>
public static class CodexRollout
{
    internal const string SessionMetaType = "session_meta";
    internal const string TaskStartedType = "task_started";
    internal const string TaskCompleteType = "task_complete";
    internal const string TurnAbortedType = "turn_aborted";

    private static readonly string[] QuotedUsefulTypes =
    {
        "\"" + SessionMetaType + "\"",
        "\"" + TaskStartedType + "\"",
        "\"" + TaskCompleteType + "\"",
        "\"" + TurnAbortedType + "\"",
    };

    /// <summary>
    /// 본문을 보관하지 않고 UTF-8 줄의 최상위 timestamp만 읽는다. 보통 첫 필드이므로 큰 본문은 해석하지 않는다.
    /// </summary>
    public static long ReadTime(ReadOnlySpan<byte> line)
    {
        try
        {
            var reader = new Utf8JsonReader(line);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return 0;
            }

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return 0;
                }

                bool isTimestamp = reader.ValueTextEquals("timestamp");
                if (!reader.Read())
                {
                    return 0;
                }

                if (isTimestamp)
                {
                    return reader.TokenType == JsonTokenType.String && reader.TryGetDateTimeOffset(out DateTimeOffset time)
                        ? time.ToUnixTimeMilliseconds()
                        : 0;
                }

                reader.Skip();
            }
        }
        catch (JsonException)
        {
        }

        return 0;
    }

    /// <summary>
    /// 메타데이터나 턴 이벤트일 수 있는 줄인지 문자열로 빠르게 본다. 사용자 메시지 제목은 <see cref="ReadUserTitle"/>로 따로 읽는다.
    /// rollout 파일은 1GB 가까이 커지기도 해서, 수집기가 쓰지 않는 줄을 메모리에 모으지 않도록 미리 거를 때 쓴다.
    /// </summary>
    public static bool MayBeUseful(string line)
    {
        foreach (string quotedType in QuotedUsefulTypes)
        {
            if (line.Contains(quotedType, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 사용자 메시지에서 제목으로 쓸 첫 줄을 최대 80자만 꺼낸다. 본문 전체를 보관하거나 기록하지 않는다.
    /// </summary>
    public static string? ReadUserTitle(string line)
    {
        if (!line.Contains("\"input_text\"", StringComparison.Ordinal))
        {
            return null;
        }

        using JsonDocument? document = JsonFields.ParseObject(line);
        if (document == null
            || !TryGetPayload(document.RootElement, "response_item", out JsonElement payload)
            || JsonFields.String(payload, "type") != "message"
            || JsonFields.String(payload, "role") != "user"
            || !payload.TryGetProperty("content", out JsonElement content)
            || content.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        JsonElement metadata = default;
        if (payload.TryGetProperty("internal_chat_message_metadata_passthrough", out JsonElement messageMetadata)
            && messageMetadata.ValueKind == JsonValueKind.Object)
        {
            messageMetadata.TryGetProperty("content_item_metadata", out metadata);
        }

        for (int i = 0; i < content.GetArrayLength(); i++)
        {
            JsonElement item = content[i];
            if (item.ValueKind != JsonValueKind.Object || JsonFields.String(item, "type") != "input_text")
            {
                continue;
            }

            string? provenanceType = null;
            if (metadata.ValueKind == JsonValueKind.Array && i < metadata.GetArrayLength()
                && metadata[i].ValueKind == JsonValueKind.Object
                && metadata[i].TryGetProperty("provenance", out JsonElement provenance)
                && provenance.ValueKind == JsonValueKind.Object)
            {
                provenanceType = JsonFields.String(provenance, "type");
            }

            // 저장소 지시문과 환경 정보도 role=user다. 사람이 입력한 본문만 제목으로 쓴다.
            if (provenanceType != null && provenanceType != "user")
            {
                continue;
            }

            ReadOnlySpan<char> text = JsonFields.String(item, "text").AsSpan().TrimStart();
            if (provenanceType == null
                && (text.StartsWith("# AGENTS.md instructions", StringComparison.Ordinal)
                    || text.StartsWith("<environment_context>", StringComparison.Ordinal)
                    || text.StartsWith("<user_instructions>", StringComparison.Ordinal)))
            {
                continue;
            }

            int newline = text.IndexOfAny('\r', '\n');
            if (newline >= 0)
            {
                text = text[..newline];
            }

            int length = Math.Min(text.Length, 80);
            if (length > 0 && length < text.Length && char.IsHighSurrogate(text[length - 1]))
            {
                length--;
            }

            text = text[..length].TrimEnd();
            if (!text.IsEmpty)
            {
                return text.ToString();
            }
        }

        return null;
    }

    /// <summary>
    /// 줄의 type이 <paramref name="type"/>이면 payload 객체를 꺼낸다.
    /// </summary>
    internal static bool TryGetPayload(JsonElement root, string type, out JsonElement payload)
    {
        payload = default;
        return JsonFields.String(root, "type") == type
            && root.TryGetProperty("payload", out payload)
            && payload.ValueKind == JsonValueKind.Object;
    }

    /// <summary>
    /// 줄의 timestamp("2026-11-26T00:45:22.437Z")를 밀리초 시각으로 바꾼다. 없거나 읽을 수 없으면 0이다.
    /// </summary>
    internal static long TimeOf(JsonElement root)
    {
        string? text = JsonFields.String(root, "timestamp");
        if (text != null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset time))
        {
            return time.ToUnixTimeMilliseconds();
        }

        return 0;
    }
}

/// <summary>
/// rollout 파일 첫 줄(type이 session_meta)에 적힌 스레드 정보.
/// </summary>
internal sealed record CodexSessionMeta(string ThreadId, string Cwd, string? Originator, bool IsConversation, long Time, string? ParentThreadId)
{
    // 사람이 대화하는 스레드의 source. vscode는 Codex 데스크톱 앱과 VS Code 확장, cli는 터미널(codex-tui)이다.
    // 서브에이전트는 source가 {"subagent": {...}} 객체라서 문자열로 읽히지 않는다. 일회성 실행(codex exec)은 "exec"다.
    private static readonly string[] ConversationSources = { "vscode", "cli" };

    // 사람이 대화하는 스레드의 thread_source. 예전 기록에는 이 필드가 없다(null).
    // subagent(서브에이전트), guardian_review(승인 검토 서브에이전트), automation(예약 작업)은 칸을 받지 않는다.
    private static readonly string?[] ConversationThreadSources = { null, "user", "chatgpt_handoff" };

    public static CodexSessionMeta? Parse(string line)
    {
        using JsonDocument? document = JsonFields.ParseObject(line);
        if (document == null)
        {
            return null;
        }

        JsonElement root = document.RootElement;
        if (!CodexRollout.TryGetPayload(root, CodexRollout.SessionMetaType, out JsonElement payload))
        {
            return null;
        }

        string? threadId = JsonFields.String(payload, "id");
        if (string.IsNullOrEmpty(threadId))
        {
            return null;
        }

        string? source = JsonFields.String(payload, "source");
        string? threadSource = JsonFields.String(payload, "thread_source");
        bool isConversation = source != null
            && ConversationSources.Contains(source)
            && ConversationThreadSources.Contains(threadSource);

        string? parentThreadId = null;
        if (payload.TryGetProperty("source", out JsonElement sourceObject) && sourceObject.ValueKind == JsonValueKind.Object
            && sourceObject.TryGetProperty("subagent", out JsonElement subagent) && subagent.ValueKind == JsonValueKind.Object
            && subagent.TryGetProperty("thread_spawn", out JsonElement spawn) && spawn.ValueKind == JsonValueKind.Object)
        {
            parentThreadId = JsonFields.String(spawn, "parent_thread_id");
            if (string.IsNullOrWhiteSpace(parentThreadId))
            {
                parentThreadId = null;
            }
        }

        return new CodexSessionMeta(
            threadId,
            JsonFields.String(payload, "cwd") ?? "",
            JsonFields.String(payload, "originator"),
            isConversation,
            CodexRollout.TimeOf(root),
            parentThreadId);
    }
}

internal enum CodexTurnEvent
{
    Started,
    Completed,
    Aborted
}

/// <summary>
/// 턴의 시작과 끝을 알리는 rollout 줄(type이 event_msg이고 payload.type이 task_started, task_complete, turn_aborted).
/// </summary>
internal sealed record CodexTurnRecord(CodexTurnEvent Event, long Time)
{
    public static CodexTurnRecord? Parse(string line)
    {
        using JsonDocument? document = JsonFields.ParseObject(line);
        if (document == null)
        {
            return null;
        }

        JsonElement root = document.RootElement;
        if (!CodexRollout.TryGetPayload(root, "event_msg", out JsonElement payload))
        {
            return null;
        }

        long time = CodexRollout.TimeOf(root);
        switch (JsonFields.String(payload, "type"))
        {
            case CodexRollout.TaskStartedType:
                return new CodexTurnRecord(CodexTurnEvent.Started, time);
            case CodexRollout.TaskCompleteType:
                return new CodexTurnRecord(CodexTurnEvent.Completed, time);
            case CodexRollout.TurnAbortedType:
                return new CodexTurnRecord(CodexTurnEvent.Aborted, time);
            default:
                return null;
        }
    }
}

/// <summary>
/// Codex 제목 색인(%USERPROFILE%\.codex\session_index.jsonl) 한 줄. 스레드 이름을 바꾸면 같은 id로 새 줄이 덧붙는다.
/// </summary>
internal sealed record CodexIndexRecord(string ThreadId, string? ThreadName)
{
    public static CodexIndexRecord? Parse(string line)
    {
        using JsonDocument? document = JsonFields.ParseObject(line);
        if (document == null)
        {
            return null;
        }

        JsonElement root = document.RootElement;
        string? threadId = JsonFields.String(root, "id");
        if (string.IsNullOrEmpty(threadId))
        {
            return null;
        }

        return new CodexIndexRecord(threadId, JsonFields.String(root, "thread_name"));
    }
}
